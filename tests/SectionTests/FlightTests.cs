using System;
using ZenithFocus.Sections;

namespace SectionTests;

/// <summary>
/// Whole flights against a game with a virtual clock. A section framed by the game itself is a long frame, so the
/// question is always the same: was everything ready before the camera got there, and without a long update of our own?
/// </summary>
static class FlightTests
{
    /// <summary>What a section full of tiles costs.</summary>
    const double Full = 27;

    static readonly (int Width, int Height)[] Screens = [(1280, 720), (2560, 1440)];

    public static void Dives_find_every_section_ready()
    {
        // The starts are spread over all positions inside a section.
        for (int start = 0; start < 60; start++)
        {
            foreach (var screen in Screens)
            {
                foreach (var (x, y) in new[] { (1.25f, 1.25f), (-1.25f, 1.25f), (0, 1.25f), (1.25f, 0), (-1.25f, -1.25f) })
                {
                    var flight = new Flight(screen, 3000 + start * 97 % 200, (y < 0 ? 1900 : 300) + start * 61 % 150, Full);
                    flight.Fly(600, 0, 0);
                    flight.StartCounting();
                    flight.Fly(1100, x, y);
                    flight.CheckSmooth($"{screen}, start {start}, direction {x},{y}");
                }
            }
        }
    }

    public static void One_second_after_entering_a_world()
    {
        for (int start = 0; start < 60; start++)
        {
            foreach (var screen in Screens)
            {
                var flight = new Flight(screen, 3000 + start * 97 % 200, 300 + start * 61 % 150, Full);
                flight.Fly(60, 0, 0);
                flight.StartCounting();
                flight.Fly(1100, 1.25f, 1.25f);
                flight.CheckReady($"{screen}, start {start}");
            }
        }
    }

    public static void From_cheap_sky_into_full_ground()
    {
        // The measured cost per column is far too low when the first full section starts.
        for (int start = 0; start < 40; start++)
        {
            foreach (var screen in Screens)
            {
                var flight = new Flight(screen, 3000 + start * 97 % 200, 80 + start * 61 % 150, Full) { SectionMs = (_, y) => y < 5 ? 4 : Full };
                flight.Fly(300, 0, 0);
                flight.StartCounting();
                flight.Fly(1400, 0.6f, 1.25f);
                flight.CheckSmooth($"{screen}, start {start}");
            }
        }
    }

    public static void Turning_around_suddenly()
    {
        for (int start = 0; start < 60; start++)
        {
            foreach (var screen in Screens)
            {
                var flight = new Flight(screen, 3000 + start * 97 % 200, 900 + start * 61 % 150, Full);
                flight.Fly(600, 0, 0);
                flight.StartCounting();
                flight.Fly(500, 1.25f, 0);
                flight.Fly(300, 0, 1.25f);
                flight.Fly(400, -1.25f, 0);
                flight.Fly(300, 1.25f, -1.25f);
                flight.CheckSmooth($"{screen}, start {start}");
            }
        }
    }

    public static void After_a_teleport_the_game_frames_the_view_and_nothing_else()
    {
        foreach (var screen in Screens)
        {
            var flight = new Flight(screen, 3000, 900, Full);
            flight.Fly(600, 1.25f, 0);
            flight.StartCounting();
            // More than 80 tiles from the next section on every side, at both sizes.
            flight.Teleport(screen.Width == 1280 ? 6060 : 6010, screen.Width == 1280 ? 1240 : 1220);
            flight.Fly(1, 0, 0);
            int inView = flight.FramedByGame;
            Check.True(inView >= 1, $"{screen}: the view itself is the game's");
            flight.Fly(400, 0, 0);
            flight.Fly(600, 1.25f, 1.25f);
            Check.Equal(inView, flight.FramedByGame, $"{screen}: sections framed by the game after the teleport");
            Check.Equal(flight.FramedByGame, flight.LeftToGame, $"{screen}: the planner noticed them");
        }
    }

    public static void Two_updates_per_draw_and_an_overloaded_game()
    {
        // Frame skip: the camera stands still in one update and moves twice as far in the next.
        for (int start = 0; start < 60; start++)
        {
            foreach (var screen in Screens)
            {
                var flight = new Flight(screen, 3000 + start * 97 % 200, 300 + start * 61 % 150, Full) { UpdatesPerDraw = 2, Interval = 25 };
                flight.Fly(1500, 0, 0);
                flight.StartCounting();
                flight.Fly(1100, 1.25f, 1.25f);
                flight.CheckSmooth($"{screen}, start {start}");
            }
        }
    }

    public static void An_overloaded_game_standing_still_only_gets_urgent_work()
    {
        var slow = new Flight(Screens[0], 3060, 990, Full) { Interval = 25 };
        slow.Fly(40, 0, 0);
        slow.Fly(3000, 0, 0);
        var normal = new Flight(Screens[0], 3060, 990, Full);
        normal.Fly(3040, 0, 0);
        Check.True(slow.Finished < normal.Finished, $"{slow.Finished} sections in a slow game, {normal.Finished} otherwise");
        slow.StartCounting();
        slow.Fly(300, 0, 0);
        Check.Equal(0.0, slow.LongestMs, "no work once only far sections are left");
    }

    public static void Standing_still_ends()
    {
        var flight = new Flight(Screens[1], 3000, 900, Full);
        flight.Fly(3000, 0, 0);
        flight.StartCounting();
        flight.Fly(100, 0, 0);
        Check.Equal(0.0, flight.LongestMs, "no work once both rings are done");
    }

    sealed class Flight
    {
        const int WorldWidth = 8400, WorldHeight = 2400;

        readonly SectionPlanner _planner = new(WorldWidth, WorldHeight);
        readonly bool[,] _framed = new bool[42, 16];
        readonly int[,] _columns = new int[42, 16];
        readonly int[,] _finishedAt = new int[42, 16];
        readonly (int Width, int Height) _screen;
        float _x, _y, _pendingX, _pendingY;
        int _update;
        double _costliestColumn;
        int _leftToGameBefore;

        public Func<int, int, double> SectionMs;
        public double Interval = 1000.0 / 60;
        public int UpdatesPerDraw = 1;

        public int FramedByGame { get; private set; }
        public double LongestMs { get; private set; }
        public int ShortestLead { get; private set; }
        public int Finished => _planner.Finished;
        public int LeftToGame => _planner.LeftToGame - _leftToGameBefore;

        /// <summary>The position is the top left tile of the screen.</summary>
        public Flight((int Width, int Height) screen, float tileX, float tileY, double sectionMs)
        {
            _screen = screen;
            SectionMs = (_, _) => sectionMs;
            Teleport(tileX, tileY);
            StartCounting();
        }

        public void StartCounting()
        {
            (FramedByGame, LongestMs, _costliestColumn, ShortestLead) = (0, 0, 0, int.MaxValue);
            _leftToGameBefore = _planner.LeftToGame;
        }

        public void Teleport(float tileX, float tileY) => (_x, _y) = (tileX * 16, tileY * 16);

        /// <summary>Speed in tiles per update.</summary>
        public void Fly(int updates, float speedX, float speedY)
        {
            for (int i = 0; i < updates; i++)
            {
                Update();
                _pendingX += speedX * 16;
                _pendingY += speedY * 16;
                if (++_update % UpdatesPerDraw == 0)
                {
                    (_x, _y) = (_x + _pendingX, _y + _pendingY);
                    (_pendingX, _pendingY) = (0, 0);
                }
                // With or without a draw: the game also looks at the view at the end of an update.
                FrameWhatIsInView();
            }
        }

        public void CheckReady(string flight)
        {
            Check.Equal(0, FramedByGame, flight + ": sections that came into view unfinished");
            Check.True(LongestMs <= 4 + _costliestColumn, $"{flight}: longest update {LongestMs:0.00} ms");
        }

        public void CheckSmooth(string flight)
        {
            CheckReady(flight);
            // A lead of one or two updates would mean that the last-moment rule did the work.
            Check.True(ShortestLead > 2, $"{flight}: a section was ready only {ShortestLead} updates before");
        }

        Area View() => SectionPlanner.VisibleTiles(_x, _y, _screen.Width, _screen.Height, 192, WorldWidth, WorldHeight);

        void Update()
        {
            _planner.CountInterval(Interval);
            _planner.MoveCamera(_x, _y);
            var near = _planner.Look(View());
            for (int y = near.FirstY; y <= near.LastY; y++)
            {
                for (int x = near.FirstX; x <= near.LastX; x++)
                {
                    if (_framed[x, y])
                        _planner.SeeFramed(x, y);
                    else
                        _planner.SeeUnframed(x, y);
                }
            }
            _planner.Plan();

            double spent = 0;
            while (_planner.TryNext(spent, out var next))
            {
                var (x, y) = (next.SectionX, next.SectionY);
                Check.True(!_framed[x, y], "a finished section is not touched again");
                Check.Equal(_columns[x, y], next.Column, "next column");
                int columns = SectionPlanner.ColumnsOf(x, WorldWidth);
                double ms = SectionMs(x, y) / columns;
                _costliestColumn = Math.Max(_costliestColumn, ms);
                spent += ms;
                _columns[x, y]++;
                bool done = _planner.ColumnDone(ms);
                Check.Equal(_columns[x, y] == columns, done, "done with the last column");
                if (done)
                    (_framed[x, y], _finishedAt[x, y]) = (true, _update);
            }
            LongestMs = Math.Max(LongestMs, spent);
        }

        void FrameWhatIsInView()
        {
            var view = View();
            for (int y = view.FirstY / 150; y <= view.LastY / 150; y++)
            {
                for (int x = view.FirstX / 200; x <= view.LastX / 200; x++)
                {
                    if (!_framed[x, y])
                    {
                        (_framed[x, y], _columns[x, y]) = (true, 0);
                        FramedByGame++;
                    }
                    else if (_finishedAt[x, y] > 0)
                    {
                        ShortestLead = Math.Min(ShortestLead, _update - _finishedAt[x, y]);
                        _finishedAt[x, y] = 0;
                    }
                }
            }
        }
    }
}
