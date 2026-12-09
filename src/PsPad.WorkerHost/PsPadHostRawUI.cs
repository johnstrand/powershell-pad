using System;
using System.Management.Automation.Host;

namespace PsPad.WorkerHost
{
    internal sealed class PsPadHostRawUI : PSHostRawUserInterface
    {
        private readonly object _sync = new object();
        private ConsoleColor _foregroundColor = ConsoleColor.Gray;
        private ConsoleColor _backgroundColor = ConsoleColor.Black;
        private Coordinates _cursorPosition = new Coordinates(0, 0);
        private Coordinates _windowPosition = new Coordinates(0, 0);
        private Size _bufferSize = new Size(120, 3000);
        private Size _windowSize = new Size(120, 40);
        private string _windowTitle = "PsPad";

        public void UpdateSize(int width, int height)
        {
            lock (_sync)
            {
                var safeWidth = Math.Max(40, Math.Min(width, 500));
                var safeHeight = Math.Max(10, Math.Min(height, 200));
                _bufferSize = new Size(safeWidth, 3000);
                _windowSize = new Size(safeWidth, safeHeight);
            }
        }

        public override ConsoleColor BackgroundColor
        {
            get { lock (_sync) return _backgroundColor; }
            set { lock (_sync) _backgroundColor = value; }
        }

        public override Size BufferSize
        {
            get { lock (_sync) return _bufferSize; }
            set
            {
                lock (_sync)
                {
                    _bufferSize = new Size(Math.Max(40, value.Width), Math.Max(10, value.Height));
                }
            }
        }

        public override Coordinates CursorPosition
        {
            get { lock (_sync) return _cursorPosition; }
            set { lock (_sync) _cursorPosition = value; }
        }

        public override int CursorSize
        {
            get => 25;
            set { }
        }

        public override ConsoleColor ForegroundColor
        {
            get { lock (_sync) return _foregroundColor; }
            set { lock (_sync) _foregroundColor = value; }
        }

        public override bool KeyAvailable => false;

        public override Size MaxPhysicalWindowSize => new Size(500, 200);

        public override Size MaxWindowSize => new Size(500, 200);

        public override Coordinates WindowPosition
        {
            get { lock (_sync) return _windowPosition; }
            set { lock (_sync) _windowPosition = value; }
        }

        public override Size WindowSize
        {
            get { lock (_sync) return _windowSize; }
            set
            {
                lock (_sync)
                {
                    _windowSize = new Size(Math.Max(40, value.Width), Math.Max(10, value.Height));
                }
            }
        }

        public override string WindowTitle
        {
            get { lock (_sync) return _windowTitle; }
            set { lock (_sync) _windowTitle = value ?? "PsPad"; }
        }

        public override void FlushInputBuffer() { }

        public override BufferCell[,] GetBufferContents(Rectangle rectangle)
            => new BufferCell[0, 0];

        public override KeyInfo ReadKey(ReadKeyOptions options)
            => new KeyInfo(0, '\0', 0, false);

        public override void ScrollBufferContents(Rectangle source, Coordinates destination, Rectangle clip, BufferCell fill) { }

        public override void SetBufferContents(Coordinates origin, BufferCell[,] contents) { }

        public override void SetBufferContents(Rectangle rectangle, BufferCell fill) { }
    }
}
