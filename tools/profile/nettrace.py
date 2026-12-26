"""Reads the CPU samples of a .nettrace file that the .NET runtime wrote and prints where the time went.

Recording and reading the tables: see README.md. Only the standard library is used.
"""
import argparse
import bisect
import re
import struct
import sys
import unicodedata
from collections import Counter
from datetime import datetime, timezone

WRAP = (1 << 64) - 1
SAMPLE = 'sample'
UNNAMED = '(不明)'
GAP_MS = 10  # Steps between samples are normally 1 to 3 ms. Longer ones are counted as time without samples.
EXTERNAL, MANAGED = 1, 2  # what the runtime writes into a sample: the thread was in native code / in managed code

# The game loads mods from memory, so their modules have no path. These have none either, or are parts of the game.
NOT_A_MOD = re.compile(r'(tModLoader|Terraria|TerrariaHooks|FNA|ReLogic|System|Microsoft|netstandard|mscorlib|MonoMod|Mono\.Cecil|HookGen|DMDASM|Anonymously Hosted.*|Newtonsoft\.Json|log4net)([.,].*)?$')
# Methods that MonoMod puts between a hooked method and its hooks.
PLUMBING = ('SyncProxy', 'Hook', 'Trampoline', 'Chain', 'RemovedStub')

WAIT = re.compile(
    r'System\.Threading\.(Thread::(Sleep|Join|Yield|SpinWait|UninterruptibleSleep)|Monitor::|WaitHandle::|SpinWait::|ManualResetEventSlim::|SemaphoreSlim::|LowLevelLifoSemaphore::|Lock::)'
    r'|Microsoft\.Xna\.Framework\.Graphics\.GraphicsDevice::Present|.*::FNA3D_SwapBuffers|Interop\+Kernel32::(Sleep|WaitFor)')
# The game loop passes the last part of a frame with short spins, which are managed code.
PACING = re.compile(r'System\.Threading\.(Thread|SpinWait)::Spin|Microsoft\.Xna\.Framework\.Game::(Tick|AdvanceElapsedTime)$')
CLOCK = re.compile(r'System\.Diagnostics\.Stopwatch::|.*::QueryPerformanceCounter$')
MAIN_THREAD = re.compile(r'Terraria\.Main::(DoUpdate|DoDraw)$'), re.compile(r'(.*\.)?Program::Main$')


class Cut(Exception):
    """The file ends in the middle of something."""


def need(f, size):
    data = f.read(size)
    if len(data) < size:
        raise Cut
    return data


def objects(f):
    """(type name, content) of every object in the file. The content of the last block of a cut file is shorter than its size says."""
    if need(f, 8) != b'Nettrace':
        raise ValueError('not a .nettrace file')
    need(f, 24)
    while True:
        tag = need(f, 1)
        if tag == b'\1':
            return
        if tag != b'\5':
            raise ValueError(f'unexpected tag {tag[0]} at byte {f.tell() - 1}')
        need(f, 2)
        _, reader_version, length = struct.unpack('<iii', need(f, 12))
        name = need(f, length).decode()
        need(f, 1)
        if reader_version > 4:
            raise ValueError(f'{name} needs a reader for version {reader_version}, this one knows version 4')
        if name == 'Trace':
            yield name, need(f, 48)
        else:
            size, = struct.unpack('<i', need(f, 4))
            need(f, -f.tell() % 4)
            content = f.read(size)
            yield name, content
            if len(content) < size:
                raise Cut
        need(f, 1)


def varint(data, pos):
    value = shift = 0
    while True:
        byte = data[pos]
        pos += 1
        value |= (byte & 127) << shift
        if byte < 128:
            return value, pos
        shift += 7


def strings(data, pos, count):
    """Zero-terminated UTF-16 strings, and the position after them."""
    found = []
    for _ in range(count):
        end = data.find(b'\0\0', pos)
        while (end - pos) & 1:
            end = data.find(b'\0\0', end + 1)
        if end < 0:
            raise IndexError
        found.append(data[pos:end].decode('utf-16-le', 'replace'))
        pos = end + 2
    return found, pos


class Method:
    __slots__ = 'start', 'size', 'module', 'born', 'space', 'name', 'dynamic'

    def __init__(self, start, size, module, born, space, name, dynamic):
        self.start, self.size, self.module, self.born, self.space, self.name, self.dynamic = start, size, module, born, space, name, dynamic


class Timing:
    """When one thread was sampled."""

    def __init__(self, time):
        self.first = self.last = time
        self.steps, self.gaps = Counter(), []


class Trace:
    """Everything in the file. samples counts (thread, kind, epoch, stack as raw addresses).

    The runtime uses the memory of discarded methods again. epoch goes up when code is loaded after an unload, so that an address
    can be looked up among the methods of its time."""

    def __init__(self, path, start=0.0, end=None):
        self.samples, self.timing, self.lost = Counter(), {}, 0
        self.methods, self.entries, self.module_of = {}, {}, {}
        self.assemblies, self.modules = {}, {}
        self.epoch, self.unloaded, self.last_time, self.cut, self.rundown = 0, False, 0, False, False
        self._events, self._sequence, self._broken, stacks = {}, {}, False, {}
        with open(path, 'rb') as f:
            try:
                for name, data in objects(f):
                    if self._broken:
                        raise ValueError('an event goes past the end of its block, and this is not the end of the file')
                    if name == 'Trace':
                        self._read_header(data)
                        self._first = self.sync + int(start * self.frequency)
                        self._end = WRAP if end is None else self.sync + int(end * self.frequency)
                    elif name == 'StackBlock':
                        self._read_stacks(data, stacks)
                    elif name == 'SPBlock':
                        stacks.clear()
                    elif name in ('EventBlock', 'MetadataBlock'):
                        self._read_events(data, stacks)
            except Cut:
                self.cut = True

    def _read_header(self, data):
        year, month, _, day, hour, minute, second, ms, self.sync, self.frequency, pointer, _, _, self.rate = struct.unpack('<8Hqq4i', data)
        self.started = datetime(year, month, day, hour, minute, second, ms * 1000, timezone.utc)
        if pointer != 8:
            raise ValueError('only recordings of 64-bit programs can be read')

    @staticmethod
    def _read_stacks(data, stacks):
        if len(data) < 8:
            return
        number, count = struct.unpack_from('<ii', data)
        pos = 8
        for number in range(number, number + count):
            length = int.from_bytes(data[pos:pos + 4], 'little')
            pos += 4 + length
            if pos > len(data):
                return
            stacks[number] = data[pos - length:pos]

    def _read_events(self, data, stacks):
        if len(data) < 20:
            return
        pos, flags, _, latest = struct.unpack_from('<HHqq', data)
        self.last_time = max(self.last_time, latest)
        try:
            (self._read_compressed if flags & 1 else self._read_plain)(data, pos, stacks)
        except (IndexError, struct.error):
            self._broken = True  # Normal for the last block of a cut file.

    def _read_plain(self, data, pos, stacks):
        while pos < len(data):
            size, meta, number, thread, capture, _, stack, time = struct.unpack_from('<iIIqqiiq', data, pos)
            length, = struct.unpack_from('<i', data, pos + 76)
            meta &= 0x7fffffff
            if meta:
                self._check_sequence(capture, number)
            content = data[pos + 80:pos + 80 + length]
            if len(content) < length:
                raise IndexError
            event = self._read_metadata if meta == 0 else self._events[meta]
            if event is SAMPLE:
                self._add_sample(thread, content[0], stacks.get(stack, b''), time)
            elif event:
                event(content)
            pos += 4 + size

    def _read_compressed(self, data, pos, stacks):
        size, events = len(data), self._events
        meta = thread = capture = number = stack = time = length = 0
        while pos < size:
            flags = data[pos]
            pos += 1
            if flags & 1:
                meta, pos = varint(data, pos)
            if flags & 2:
                self._sequence[capture] = number
                step, pos = varint(data, pos)
                capture, pos = varint(data, pos)
                _, pos = varint(data, pos)
                number = (number + step + (meta != 0)) & 0xffffffff
                if meta:
                    self._check_sequence(capture, number)
            elif meta:
                number += 1
            if flags & 4:
                thread, pos = varint(data, pos)
            if flags & 8:
                stack, pos = varint(data, pos)
            step, pos = varint(data, pos)
            time = (time + step) & WRAP
            if flags & 16:
                pos += 16
            if flags & 32:
                pos += 16
            if flags & 128:
                length, pos = varint(data, pos)
            start = pos
            pos += length
            if pos > size:
                raise IndexError
            event = events[meta] if meta else self._read_metadata
            if event is SAMPLE:
                self._add_sample(thread, data[start], stacks.get(stack, b''), time)
            elif event:
                event(data[start:pos])
        self._sequence[capture] = number

    def _check_sequence(self, capture, number):
        """Every thread numbers its events, also those that found no room in the buffer."""
        before = self._sequence.get(capture)
        if before and number > before + 1:
            self.lost += number - before - 1
        self._sequence[capture] = number

    def _add_sample(self, thread, kind, stack, time):
        if not self._first <= time < self._end:
            return
        self.samples[thread, kind, self.epoch, stack] += 1
        timing = self.timing.get(thread)
        if timing is None:
            self.timing[thread] = Timing(time)
            return
        step = (time - timing.last) * 1000 / self.frequency
        timing.last = time
        if step > GAP_MS:
            timing.gaps.append(step)
        else:
            timing.steps[round(step, 1)] += 1

    def _read_metadata(self, data):
        number, = struct.unpack_from('<i', data)
        (provider,), pos = strings(data, 4, 1)
        event, = struct.unpack_from('<i', data, pos)
        rundown = provider.endswith('Rundown')
        if provider == 'Microsoft-DotNETCore-SampleProfiler':
            handler = SAMPLE
        elif provider == 'Microsoft-Windows-DotNETRuntime':
            handler = {143: self._method, 144: self._unload, 142: self._unload, 152: self._module, 154: self._assembly, 159: self._entry, 72: self._details}.get(event)
        elif rundown:
            handler = {143: self._method, 144: self._method, 153: self._module, 154: self._module, 155: self._assembly, 156: self._assembly}.get(event)
            self.rundown = True
        else:
            handler = None
        self._events[number] = handler

    def _method(self, data):
        _, module, start, size, _, flags = struct.unpack_from('<QQQIII', data)
        versions = self.methods.setdefault(start, [])
        (space, name), _ = strings(data, 36, 2)
        if versions and (versions[-1].space, versions[-1].name) == (space, name):
            return  # The list at the end of the recording repeats what is known.
        if self.unloaded:
            self.epoch += 1
            self.unloaded = False
        versions.append(Method(start, size, module, self.epoch, space, name, flags & 1))

    def _unload(self, data):
        self.unloaded = True

    def _entry(self, data):
        """A method of a precompiled assembly is used for the first time. Its size and module are not in this event."""
        number, = struct.unpack_from('<Q', data)
        (space, name, _), pos = strings(data, 8, 3)
        self.entries[struct.unpack_from('<Q', data, pos)[0]] = number, space, name

    def _details(self, data):
        self.module_of[struct.unpack_from('<Q', data)[0]] = struct.unpack_from('<Q', data, 24)[0]

    def _assembly(self, data):
        self.assemblies[struct.unpack_from('<Q', data)[0]] = strings(data, 28, 1)[0][0].partition(',')[0]

    def _module(self, data):
        module, assembly = struct.unpack_from('<QQ', data)
        self.modules[module] = assembly, strings(data, 24, 1)[0][0]


class Frame:
    """A method as it is shown: all its compiled versions are one frame."""
    __slots__ = 'name', 'target', 'assembly', 'kind', 'mod', 'wait', 'pacing', 'clock'

    def __init__(self, name, target, assembly, kind='', path=''):
        self.name, self.target, self.assembly, self.kind = name, target, assembly, kind
        self.mod = assembly != UNNAMED and not re.search(r'[\\/]', path) and not NOT_A_MOD.match(assembly)
        self.wait, self.pacing, self.clock = (bool(pattern.match(name)) for pattern in (WAIT, PACING, CLOCK))


def dynamic_name(name):
    """MonoMod writes whole signatures into the names of its methods. Returns the kind, a short name and the method it stands for:
    'SyncProxy<System.Void Terraria.Player:Update(System.Int32)>' -> 'SyncProxy', 'SyncProxy<Terraria.Player::Update>', 'Terraria.Player::Update'"""
    match = re.fullmatch(r'(\w+)<(.*)>(\?\d+)?', name)
    if not match:
        return '', name, name
    kind, inner = match[1], re.sub(r'^DMD<>\?\d+::', '', match[2])
    while inner != (shorter := re.sub(r'\[[^\[\]]*\]', '', inner)):
        inner = shorter
    method = inner.partition('(')[0].split(' ')[-1].replace('/', '+')
    method = re.sub(r'(?<!:):(?!:)', '::', method)
    return (kind, f'{kind}<{method}>', method) if '::' in method else (kind, name, name)


class Names:
    """Finds the method that an address belongs to."""
    UNKNOWN = Frame('(找不到名稱)', '', UNNAMED)

    def __init__(self, trace):
        self.trace = trace
        self.frames, self.cache = {}, {}
        found = [method for versions in trace.methods.values() for method in versions]
        known = set(trace.methods)
        entries = sorted(trace.entries)
        for i, start in enumerate(entries):
            if start not in known:
                # No size: up to the next known one, at most 16 KB.
                end = entries[i + 1] if i + 1 < len(entries) else start + 0x4000
                number, space, name = trace.entries[start]
                found.append(Method(start, min(end - start, 0x4000), trace.module_of.get(number), 0, space, name, 0))
        found.sort(key=lambda m: (m.start, m.born))
        self.methods, self.starts = found, [m.start for m in found]
        self.reach, reach = [], 0
        for method in found:
            reach = max(reach, method.start + method.size)
            self.reach.append(reach)
        self.types = {m.space: m.module for m in found if not m.dynamic}

    def frame(self, address, epoch):
        frame = self.cache.get(address)
        if frame is None:
            candidates, i = [], bisect.bisect_right(self.starts, address) - 1
            while i >= 0 and self.reach[i] > address:
                if address < self.methods[i].start + self.methods[i].size:
                    candidates.append(self.methods[i])
                i -= 1
            if len(candidates) > 1:
                return self.show(max(candidates, key=lambda m: (m.born <= epoch, m.born if m.born <= epoch else -m.born)))
            frame = self.cache[address] = self.show(candidates[0]) if candidates else self.UNKNOWN
        return frame

    def show(self, method):
        if method.dynamic:
            kind, name, target = dynamic_name(method.name)
        else:
            kind, name = '', f'{method.space}::{method.name}'
            target = name
        module = self.types.get(target.rpartition('::')[0], method.module) if kind == 'DMD' else method.module
        assembly, path = self.assembly(module)
        if kind in PLUMBING:
            assembly = 'MonoMod.RuntimeDetour'
        return self.named(name, target, assembly, kind, path)

    def named(self, name, target, assembly, kind, path):
        key = name, assembly
        if key not in self.frames:
            self.frames[key] = Frame(name, target, assembly, kind, path)
        return self.frames[key]

    def assembly(self, module):
        assembly, path = self.trace.modules.get(module, (None, ''))
        name = self.trace.assemblies.get(assembly) or re.split(r'[\\/]', path)[-1] or UNNAMED
        return name, path

    def stack(self, addresses, epoch):
        """Frames from the innermost to the outermost. Outer addresses are return addresses, which can lie just behind the method."""
        ips = struct.unpack(f'<{len(addresses) // 8}Q', addresses)
        frame = self.frame
        return [frame(ip - 1 if i else ip, epoch) for i, ip in enumerate(ips)]

    def hook(self, thunk):
        """The mod's method behind a frame 'Hook<...>'. It is often compiled into that frame and then missing on the stack."""
        assembly, path = self.assembly(self.types.get(thunk.target.rpartition('::')[0]))
        return self.named(thunk.target, thunk.target, assembly, '', path)


def waiting(frames, kind):
    """The method in which a thread waits, or None if it works. frames starts with the innermost."""
    if kind == EXTERNAL:
        return next((f for f in frames[:3] if f.wait), None)
    inner = frames[1] if len(frames) > 1 and frames[0].clock else frames[0]
    return inner if inner.pacing else None


def mod_entry(path, names):
    """The first method of a mod below path[0], the anchor. path ends with the innermost frame.

    A hook that called the original is skipped: what the original does is not the hook's time."""
    i = 0 if path[0].kind in PLUMBING else 1
    while i < len(path):
        if path[i].kind not in PLUMBING:
            if path[i].mod:
                return path[i]
            i += 1
            continue
        hooked, hook = path[i].target, None
        for k in range(i, len(path)):
            frame = path[k]
            if frame.kind == 'Hook':
                i, hook = k, names.hook(frame)
            elif frame.kind == 'SyncProxy' and frame.target != hooked:
                break  # The hook called another hooked method.
            elif frame.kind not in PLUMBING and frame.target == hooked:
                i, hook = k, None  # The original.
                break
            elif not (frame.mod or frame.kind in PLUMBING or frame.assembly.startswith('System')):
                break  # The hook called a method of the game.
        if hook and hook.mod:
            return hook
        i += 1
    return None


class Report:
    """The samples of the chosen threads, below the anchor if there is one."""

    def __init__(self, trace, names, threads, anchor=None):
        self.names, self.threads = names, threads
        self.total, self.kinds, self.waits = 0, Counter(), Counter()
        self.paths, self.unnamed = Counter(), 0  # (frames from the anchor inwards) -> samples that work
        self.native = Counter()
        self.anchor_waits, matches = Counter(), {}
        for (thread, kind, epoch, addresses), count in trace.samples.items():
            if thread not in threads or not addresses:
                continue
            frames = names.stack(addresses, epoch)
            self.total += count
            if frames[0] is names.UNKNOWN:
                self.unnamed += count
            wait = waiting(frames, kind)
            self.kinds['wait' if wait else 'native' if kind == EXTERNAL else 'managed'] += count
            if wait:
                self.waits[wait.name] += count
            frames.reverse()
            if anchor:
                for i, frame in enumerate(frames):
                    match = matches.get(frame)
                    if match is None:
                        match = matches[frame] = bool(anchor.search(frame.name) or anchor.search(frame.target))
                    if match:
                        frames = frames[i:]
                        break
                else:
                    continue
            if wait:
                self.anchor_waits[wait.name] += count
                continue
            path = tuple(frames)
            self.paths[path] += count
            if kind == EXTERNAL:
                self.native[path[-1]] += count
        self.work = sum(self.paths.values())

        # Every thread is sampled in every round, so the busiest one shows the rhythm.
        timing = max((trace.timing[t] for t in threads), key=lambda t: sum(t.steps.values()))
        self.steps, self.gaps = timing.steps, timing.gaps
        self.step = sum(step * n for step, n in timing.steps.items()) / max(1, sum(timing.steps.values()))
        self.seconds = (timing.last - timing.first) / trace.frequency + self.step / 1000

    def methods(self):
        """Samples by innermost frame, and by frame anywhere on the stack."""
        own, inclusive = Counter(), Counter()
        for path, count in self.paths.items():
            own[path[-1]] += count
            for frame in set(path):
                inclusive[frame] += count
        return own, inclusive

    def assemblies(self):
        own, inclusive = Counter(), Counter()
        for path, count in self.paths.items():
            own[path[-1].assembly] += count
            for assembly in {frame.assembly for frame in path}:
                inclusive[assembly] += count
        return own, inclusive

    def entries(self):
        """Samples by the mod method through which the time was entered; None: no mod below the anchor."""
        found = Counter()
        for path, count in self.paths.items():
            found[mod_entry(path, self.names)] += count
        return found

    def tree(self):
        root = [0, {}]
        for path, count in self.paths.items():
            node = root
            node[0] += count
            for frame in path:
                node = node[1].setdefault(frame, [0, {}])
                node[0] += count
        return root


def main_threads(trace, names):
    """The thread that runs the game loop."""
    seen, votes = Counter(), [Counter() for _ in MAIN_THREAD]
    for (thread, _, epoch, addresses), count in trace.samples.items():
        seen[thread] += 1
        if seen[thread] <= 3000:
            frames = names.stack(addresses, epoch)
            for pattern, vote in zip(MAIN_THREAD, votes):
                if any(pattern.match(frame.target) for frame in frames):
                    vote[thread] += count
    return next(([vote.most_common(1)[0][0]] for vote in votes if vote), [])


def width(text):
    return sum(2 if unicodedata.east_asian_width(c) in 'WF' else 1 for c in text)


def table(title, header, rows):
    """Numbers to the right, the last column is text."""
    rows = [[f'{cell:.2f}' if isinstance(cell, float) else str(cell) for cell in row] for row in rows]
    widths = [max(width(row[i]) for row in [header] + rows) for i in range(len(header) - 1)]
    print(f'\n== {title}')
    for row in [header] + rows:
        print('  '.join(' ' * (w - width(cell)) + cell for w, cell in zip(widths, row)) + '  ' + row[-1])
    if not rows:
        print('  （沒有樣本）')


def show(trace, report, args):
    size, unit = report.seconds, report.step
    per = [(name, unit / n) for name, n in (('ms/更新', args.updates), ('ms/幀', args.frames)) if n]

    def cost(samples):
        return [samples * unit / size] + [samples * each for _, each in per]

    def share(samples, of):
        return f'{100 * samples / of:.1f}%' if of else '-'

    units = ['ms/秒'] + [name for name, _ in per]
    length = (trace.last_time - trace.sync) / trace.frequency
    steps = sorted(report.steps.elements())
    print(f'錄製開始 {trace.started:%Y-%m-%d %H:%M:%S} UTC，長 {length:.1f} 秒，' + ('檔案在中途結束（程式被直接關掉或還在錄），已讀到最後一個完整的部分' if trace.cut else '檔案完整'))
    if not trace.rundown:
        print('檔案裡沒有結尾的方法清單：預先編譯的方法（.NET 本身）只知道起點，名稱可能有少數錯誤')
    print(f'分析範圍 {size:.1f} 秒，執行緒 {len(report.threads)} 條，樣本 {report.total}')
    print(f'取樣間隔（由樣本的時間戳記算出）：平均 {unit:.2f} ms，中位數 {steps[len(steps) // 2] if steps else 0:.1f} ms；執行階段設定的休息時間 {trace.rate / 1e6:g} ms')
    print(f'緩衝區滿而遺失的事件 {trace.lost}；最內層找不到名稱的樣本 {share(report.unnamed, report.total)}')

    rows = [cost(report.kinds[kind]) + [share(report.kinds[kind], report.total), label] for kind, label in
            (('managed', '執行 .NET 程式碼'), ('native', '在原生程式碼裡（繪圖驅動、系統呼叫，也可能是沒認出來的等待）'), ('wait', '等待，不算工作'))]
    rows += [cost(count) + [share(count, report.total), f'    等待：{name}'] for name, count in report.waits.most_common(6)]
    if report.gaps:
        gap = sum(report.gaps)
        rows.append([gap / size] + [gap / n for n in (args.updates, args.frames) if n] + ['-', f'沒有樣本的空檔（{len(report.gaps)} 段超過 {GAP_MS} ms：記憶體回收或電腦太忙），不算在任何方法裡'])
    table('執行緒的時間', units + ['占樣本', '狀態'], rows)

    where = f'「{args.under}」以下' if args.under else '整條執行緒'
    if args.under:
        waits = sum(report.anchor_waits.values())
        table(f'{where}的合計', units + ['樣本', ''], [cost(report.work) + [report.work, '工作'], cost(waits) + [waits, '等待']])
    if not report.work:
        return
    top, work = args.top, report.work

    entries = report.entries()
    by_mod = Counter()
    for frame, count in entries.items():
        by_mod[frame.assembly if frame else None] += count
    header = units + ['占比', '樣本']
    table(f'{where}：模組進入點，依模組', header + ['模組'], [cost(n) + [share(n, work), n, mod or '（沒有經過模組）'] for mod, n in by_mod.most_common()])
    table(f'{where}：模組進入點，依方法（前 {top}）', header + ['方法 [模組]'],
          [cost(n) + [share(n, work), n, f'{frame.name} [{frame.assembly}]'] for frame, n in entries.most_common(top + 1) if frame][:top])

    own, inclusive = report.assemblies()
    table(f'{where}：依組件', ['自身 ' + u for u in units] + ['含呼叫 ' + u for u in units] + ['含呼叫占比', '組件'],
          [cost(own[name]) + cost(n) + [share(n, work), name] for name, n in sorted(inclusive.items(), key=lambda x: (-own[x[0]], -x[1]))[:top]])
    own, inclusive = report.methods()
    table(f'{where}：方法，依自身時間（前 {top}）', header + ['其中原生', '方法 [組件]'],
          [cost(n) + [share(n, work), n, share(report.native[f], n), f'{f.name} [{f.assembly}]'] for f, n in own.most_common(top)])
    table(f'{where}：方法，含呼叫的時間（前 {top}）', header + ['方法 [組件]'],
          [cost(n) + [share(n, work), n, f'{f.name} [{f.assembly}]'] for f, n in inclusive.most_common(top)])

    if args.tree:
        rows = []

        def walk(node, depth):
            for frame, child in sorted(node[1].items(), key=lambda x: -x[1][0]):
                if child[0] * 100 >= args.tree * work:
                    rows.append(cost(child[0]) + [share(child[0], work), '  ' * depth + f'{frame.name} [{frame.assembly}]'])
                    walk(child, depth + 1)
        sys.setrecursionlimit(20000)
        walk(report.tree(), 0)
        table(f'{where}：呼叫樹（{args.tree:g}% 以上）', units + ['占比', '方法 [組件]'], rows)


def main():
    parser = argparse.ArgumentParser(description='Prints where the time of a recorded .NET program went. See README.md.')
    parser.add_argument('file')
    threads = parser.add_mutually_exclusive_group()
    threads.add_argument('--main', action='store_true', help="only the game's main thread (default)")
    threads.add_argument('--all', action='store_true', help='all threads')
    parser.add_argument('--under', metavar='REGEX', help=r'only samples with a matching method on the stack, for example "Terraria.Player::Update$"')
    parser.add_argument('--tree', type=float, metavar='PERCENT', help='also print the call tree, without branches below this share')
    parser.add_argument('--from', type=float, default=0, dest='start', metavar='SECONDS', help='seconds after the start of the recording')
    parser.add_argument('--to', type=float, dest='end', metavar='SECONDS')
    parser.add_argument('--updates', type=int, metavar='N', help='game updates in the analysed time, for ms per update')
    parser.add_argument('--frames', type=int, metavar='N', help='frames in the analysed time, for ms per frame')
    parser.add_argument('--top', type=int, default=25, metavar='N', help='rows per table')
    args = parser.parse_args()
    sys.stdout.reconfigure(encoding='utf-8')
    trace = Trace(args.file, args.start, args.end)
    if not trace.samples:
        sys.exit('no samples in this time range')
    names = Names(trace)
    threads = list(trace.timing) if args.all else main_threads(trace, names)
    if not threads:
        sys.exit("the game's main thread is not in this time range; --all shows all threads")
    show(trace, Report(trace, names, threads, re.compile(args.under) if args.under else None), args)


if __name__ == '__main__':
    main()
