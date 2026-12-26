"""Tests tools/profile/nettrace.py on recordings of a program that burns known amounts of time.

  python test_nettrace.py          the tests, about 90 seconds
  python test_nettrace.py cost     how much a recording slows the program down and how large the file gets
"""
import os
import re
import struct
import subprocess
import sys
import tempfile
import time
import unittest

HERE = os.path.dirname(os.path.abspath(__file__))
TOOL = os.path.join(HERE, '..', '..', 'tools', 'profile', 'nettrace.py')
PROGRAM = os.path.join(HERE, 'bin', 'Release', 'net8.0', 'ProfileTests.dll')
sys.path.insert(0, os.path.dirname(TOOL))
sys.dont_write_bytecode = True
import nettrace

RECORD = {
    'DOTNET_EnableEventPipe': '1',
    'DOTNET_EventPipeOutputStreaming': '1',
    'DOTNET_EventPipeConfig': 'Microsoft-DotNETCore-SampleProfiler:0:5,Microsoft-Windows-DotNETRuntime:0x6000000018:5',
}


def start(file, *args):
    env = {**os.environ, **RECORD, 'DOTNET_EventPipeOutputPath': file} if file else dict(os.environ)
    return subprocess.Popen(['dotnet', PROGRAM, *map(str, args)], env=env, stdout=subprocess.PIPE, text=True)


def finish(process):
    output, _ = process.communicate()
    if process.returncode:
        raise RuntimeError(f'the test program ended with {process.returncode}')
    return [line.split('\t') for line in output.splitlines()]


def report(trace, under=None, everything=False):
    names = nettrace.Names(trace)
    threads = list(trace.timing) if everything else nettrace.main_threads(trace, names)
    return nettrace.Report(trace, names, threads, re.compile(under) if under else None)


class Recorded(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        subprocess.run(['dotnet', 'build', os.path.join(HERE, 'ProfileTests.csproj'), '-c', 'Release', '--nologo', '-v', 'q',
                        '-nodeReuse:false', '-p:UseSharedCompilation=false'], check=True, stdout=subprocess.DEVNULL)
        cls.folder = tempfile.TemporaryDirectory()
        cls.file = os.path.join(cls.folder.name, 'burn.nettrace')
        lines = finish(start(cls.file, 30))
        whole = nettrace.Trace(cls.file)
        _, first, last, frames = lines[0]
        cls.start, cls.end = ((int(t) - whole.sync) / whole.frequency for t in (first, last))
        cls.frames, cls.seconds = int(frames), cls.end - cls.start
        cls.known = {name: float(ms) / cls.seconds for _, name, ms in lines[1:]}  # ms per second
        cls.trace = nettrace.Trace(cls.file, cls.start, cls.end)

    @classmethod
    def tearDownClass(cls):
        cls.folder.cleanup()

    def compare(self, title, report, pairs):
        """Four standard deviations of the sampling, plus 5 % for time the program's own clock does not see."""
        print(f'\n{title}, ms per second (samples)')
        unit = report.step / report.seconds
        for name, samples in pairs:
            known, found = self.known[name], samples * unit
            print(f'  known {known:6.1f}  found {found:6.1f} ({samples:4})  {name}')
        for name, samples in pairs:
            known, found = self.known[name], samples * unit
            self.assertLess(abs(found - known), 4 * (known * unit) ** 0.5 + 0.05 * known, name)

    def test_time_per_method(self):
        found = report(self.trace)
        own, inclusive = (({frame.name: n for frame, n in counter.items()}) for counter in found.methods())
        self.compare('Inclusive time', found, [(name, inclusive.get(shown, 0)) for name, shown in {
            'FakeGame.Program::Direct': 'FakeGame.Program::Direct',
            'FakeGame.Program::CallTiny': 'FakeGame.Program::CallTiny',
            'FakeGame.Program::Checksum': 'FakeGame.Program::Checksum',
            'BurnDynamic': 'BurnDynamic',
            'Generic': 'FakeGame.Generic`1[System.Int32]::Burn',
            'lambda': next(name for name in inclusive if name.startswith('FakeGame.Program+<>c::<Main>')),
            'BurnMod.Content::PreUpdate': 'BurnMod.Content::PreUpdate',
        }.items()])
        self.compare('Own time of methods that call others', found, [(name, own.get(shown, 0)) for name, shown in {
            'FakeGame.Player::Update': 'DMD<FakeGame.Player::Update>',
            'FakeGame.Item::Use': 'DMD<FakeGame.Item::Use>',
        }.items()])
        self.compare('Waiting', found, [('wait', found.kinds['wait'])])
        checksum = next(frame for frame in found.native if frame.name == 'FakeGame.Program::Checksum')
        self.assertGreater(found.native[checksum] / own['FakeGame.Program::Checksum'], 0.9)
        self.assertEqual(0, self.trace.lost)
        self.assertLess(found.unnamed, 0.005 * found.total)

        tiny = own.get('BurnMod.Content::Tiny', 0)
        print(f'  a method of some nanoseconds: {tiny} samples of its own, {own["FakeGame.Program::CallTiny"]} charged to its caller')

    def test_time_per_mod_entry(self):
        found = report(self.trace, r'FakeGame\.Program::DoUpdate$')
        entries = {frame.name: n for frame, n in found.entries().items() if frame}
        self.known['BurnMod.Hooks::First'] = self.known['BurnMod.Hooks::Burn']
        self.assertEqual({'BurnMod.Content::PreUpdate', 'BurnMod.Content::Edited', 'BurnMod.Hooks::First', 'BurnMod.Hooks::Second', 'BurnMod.Hooks::Npc'}, set(entries))
        self.compare('By mod entry point', found, sorted(entries.items()))
        self.assertEqual({'BurnMod'}, {frame.assembly for frame in found.entries() if frame})
        # The anchor finds a hooked and edited method under its own name, and its hooks belong to it.
        below = report(self.trace, r'FakeGame\.Player::Update$')
        player = sum(self.known[name] for name in ('BurnMod.Content::PreUpdate', 'BurnMod.Hooks::Burn', 'BurnMod.Hooks::Second', 'FakeGame.Player::Update'))
        self.assertAlmostEqual(player + self.known['BurnMod.Content::Edited'] * 2 / 3, below.work * below.step / below.seconds, delta=0.06 * player)

    def test_sleeping_thread_is_not_work(self):
        everything, main = report(self.trace, everything=True), report(self.trace)
        self.assertGreater(len(everything.threads), 1)
        self.assertGreater(everything.kinds['wait'], 1.9 * main.kinds['wait'])
        self.assertLess(everything.work, 1.02 * main.work)  # The runtime's own threads do a little.

    def test_file_that_ends_early(self):
        with open(self.file, 'rb') as f:
            data = f.read()
        full = nettrace.Names(nettrace.Trace(self.file))
        short = os.path.join(self.folder.name, 'short.nettrace')
        for share in (0.5, 0.65, 0.651):
            with open(short, 'wb') as f:
                f.write(data[:int(len(data) * share)])
            trace = nettrace.Trace(short)
            self.assertTrue(trace.cut)
            self.assertFalse(trace.rundown)
            found = report(trace)
            self.assertGreater(found.work, 100)
            names, addresses = nettrace.Names(trace), set()
            for _, _, _, stack in trace.samples:
                addresses.update(struct.unpack(f'<{len(stack) // 8}Q', stack))
            pairs = [(names.frame(a - 1, 0), full.frame(a - 1, 0)) for a in addresses]
            wrong = sum(short.name != whole.name for short, whole in pairs if short is not names.UNKNOWN)
            missing = sum(short is names.UNKNOWN and whole is not full.UNKNOWN for short, whole in pairs)
            print(f'\ncut at {share:.1%}: {found.total} samples, {found.unnamed} without a name; of {len(addresses)} addresses {missing} lost their name and {wrong} have another one')
            # Names that are missing were compiled just before the cut; their events come a little later than the samples.
            self.assertLess(wrong, 0.005 * len(addresses))
            self.assertLess(found.unnamed, 0.05 * found.total)

    def test_closed_program(self):
        file = os.path.join(self.folder.name, 'killed.nettrace')
        process = start(file, 60)
        time.sleep(6)
        process.kill()
        process.communicate()
        trace = nettrace.Trace(file)
        self.assertTrue(trace.cut)
        found = report(trace, r'FakeGame\.Program::DoUpdate$')
        print(f'\nprogram killed after 6 s: {found.seconds:.1f} s of samples')
        self.assertGreater(found.seconds, 3)
        self.assertIn('BurnMod.Content::PreUpdate', {frame.name for frame in found.entries() if frame})

    def test_command_line(self):
        run = subprocess.run([sys.executable, TOOL, self.file, '--under', r'FakeGame\.Player::Update$', '--tree', '2', '--from', str(self.start), '--to', str(self.end),
                              '--updates', str(self.frames), '--frames', str(self.frames * 2)], capture_output=True, encoding='utf-8')
        self.assertEqual((0, ''), (run.returncode, run.stderr))
        row = next(line.split() for line in run.stdout.splitlines() if line.endswith('BurnMod.Content::PreUpdate [BurnMod]'))
        per_second, per_update, per_frame = map(float, row[:3])
        self.assertAlmostEqual(per_second * self.seconds / self.frames, per_update, delta=0.05)
        self.assertAlmostEqual(per_update / 2, per_frame, delta=0.02)


def text(value):
    return value.encode('utf-16-le') + b'\0\0'


class Written(unittest.TestCase):
    """Files written here, for what the runtime rarely does."""

    def write(self, *blocks):
        data = b'Nettrace' + struct.pack('<i', 20) + b'!FastSerialization.1'
        header = struct.pack('<8Hqq4i', 2026, 1, 4, 1, 0, 0, 0, 0, 0, 1000, 8, 1, 1, 1000000)
        for name, content in [('Trace', header)] + list(blocks):
            data += b'\5\5\1' + struct.pack('<iii', 2, 2, len(name)) + name.encode() + b'\6'
            if name != 'Trace':
                data += struct.pack('<i', len(content))
                data += bytes(-len(data) % 4)
            data += content + b'\6'
        with tempfile.TemporaryDirectory() as folder:
            file = os.path.join(folder, 'x.nettrace')
            with open(file, 'wb') as f:
                f.write(data + b'\1')
            return nettrace.Trace(file)

    @staticmethod
    def events(*events):
        """A block with uncompressed headers: (metadata id, sequence number, stack, time, payload)."""
        data = struct.pack('<HHqq', 20, 0, 0, max(e[3] for e in events))
        for meta, sequence, stack, at, payload in events:
            payload += bytes(-len(payload) % 4)
            data += struct.pack('<iIIqqiiq32xi', 76 + len(payload), meta, sequence, 7, 9, 0, stack, at, len(payload)) + payload
        return data

    @staticmethod
    def stacks(first, *stacks):
        return struct.pack('<ii', first, len(stacks)) + b''.join(struct.pack(f'<i{len(s)}Q', 8 * len(s), *s) for s in stacks)

    @staticmethod
    def method(start, name):
        return struct.pack('<QQQIII', start, 1, start, 100, 0, 1) + text('dynamicClass') + text(name) + text('')

    def test_plain_headers_reused_memory_reused_stack_numbers_and_lost_events(self):
        meta = [struct.pack('<i', i) + text(provider) + struct.pack('<i', event) + text('') + bytes(20) for i, (provider, event) in enumerate(
            [('Microsoft-DotNETCore-SampleProfiler', 0), ('Microsoft-Windows-DotNETRuntime', 143), ('Microsoft-Windows-DotNETRuntime', 144)], 1)]
        managed = struct.pack('<i', nettrace.MANAGED)
        trace = self.write(
            ('MetadataBlock', self.events(*[(0, 0, 0, 0, m) for m in meta])),
            ('StackBlock', self.stacks(1, [1010, 2010], [2050])),
            ('EventBlock', self.events((2, 1, 0, 1, self.method(1000, 'Old')), (2, 2, 0, 1, self.method(2000, 'Game')), (1, 3, 1, 2, managed), (1, 4, 2, 3, managed),
                                       (3, 5, 0, 4, self.method(1000, 'Old')), (2, 6, 0, 5, self.method(1000, 'New')))),
            ('SPBlock', struct.pack('<qi', 5, 0)),
            ('StackBlock', self.stacks(1, [1010, 2010])),
            ('EventBlock', self.events((1, 7, 1, 6, managed), (1, 10, 1, 7, managed))))
        names = nettrace.Names(trace)
        found = {tuple(frame.name for frame in names.stack(stack, epoch)): n for (_, _, epoch, stack), n in trace.samples.items()}
        self.assertEqual({('Old', 'Game'): 1, ('Game',): 1, ('New', 'Game'): 2}, found)
        self.assertEqual(2, trace.lost)
        self.assertFalse(trace.cut)

    def test_mod_entry_behind_hooks(self):
        def frame(name):
            kind, shown, target = nettrace.dynamic_name(name)
            return nettrace.Frame(shown, target, 'MonoMod.RuntimeDetour' if kind in nettrace.PLUMBING else {'A': 'ModA', 'B': 'ModB'}.get(target[0], 'tModLoader'), kind)

        class Names:
            hook = staticmethod(lambda thunk: frame(thunk.target))
        for path, expected in [
            ('Draw A.M::Pre', 'A.M::Pre'),
            ('Draw SyncProxy<G::X> Hook<A.H::X> A.H::X', 'A.H::X'),
            ('Draw SyncProxy<G::X> Hook<A.H::X> A.H::X DMD<G::X>', None),
            ('Draw SyncProxy<G::X> Hook<A.H::X> Hook<B.H::X> B.H::X G::X A.M::Pre', 'A.M::Pre'),
            ('Draw SyncProxy<G::X> Hook<A.H::X> A.H::X Hook<B.H::X> B.H::Helper', 'B.H::X'),
            ('Draw SyncProxy<G::X> Hook<A.H::X> A.H::X G::Other B.M::Pre', 'A.H::X'),
            ('Draw SyncProxy<G::X> Hook<A.H::X> A.H::X SyncProxy<G::Y> Hook<B.H::Y> B.H::Y', 'A.H::X'),
            ('Draw SyncProxy<G::X> Hook<A.H::X> A.H::X DMD<G::X> SyncProxy<G::Y> Hook<B.H::Y> B.H::Y', 'B.H::Y'),
            ('SyncProxy<G::X> A.H::X', 'A.H::X'),
        ]:
            entry = nettrace.mod_entry([frame(name) for name in path.split()], Names)
            self.assertEqual(expected, entry and entry.name, path)

    def test_names_of_run_time_methods(self):
        for name, shown, target in [
            ('SyncProxy<System.Void Terraria.Player:Update(System.Int32)>', 'SyncProxy<Terraria.Player::Update>', 'Terraria.Player::Update'),
            ('DMD<DMD<>?58204539::Terraria.Player::Update>', 'DMD<Terraria.Player::Update>', 'Terraria.Player::Update'),
            ('Hook<System.Void Mod.A/<>c::<Load>b__0_1(System.Action`1[[System.Int64, System.Private.CoreLib, Version=8.0.0.0]],System.Int64)>',
             'Hook<Mod.A+<>c::<Load>b__0_1>', 'Mod.A+<>c::<Load>b__0_1'),
            ('Trampoline<System.Void (System.Int64)>', 'Trampoline<System.Void (System.Int64)>', None),
            ('IL_STUB_PInvoke', 'IL_STUB_PInvoke', None),
        ]:
            self.assertEqual((shown, target or name), nettrace.dynamic_name(name)[1:])


def cost():
    for threads, depth in ((0, 10), (0, 50), (30, 10), (30, 50)):
        plain, recorded = [], []
        with tempfile.TemporaryDirectory() as folder:
            file = os.path.join(folder, 'cost.nettrace')

            def run(seconds, file):
                return float(finish(start(file, 'speed', seconds, threads, depth))[0][1])
            run(1, file)
            before = os.path.getsize(file)
            for _ in range(5):
                plain.append(run(10, None))
                recorded.append(run(10, file))
            size = (os.path.getsize(file) - before) / 9 * 60 / 2**20
            trace = nettrace.Trace(file)
            step = report(trace, everything=True).step
        slower = sorted(100 * (a / b - 1) for a, b in zip(plain, recorded))
        print(f'{threads:2} waiting threads, stacks {depth} deep: {slower[2]:5.1f} % slower ({slower[0]:.1f} to {slower[-1]:.1f} in 5 pairs), '
              f'{size:5.1f} MB per minute, a round every {step:.2f} ms', flush=True)


if __name__ == '__main__':
    if sys.argv[1:] == ['cost']:
        cost()
    else:
        unittest.main(verbosity=1)
