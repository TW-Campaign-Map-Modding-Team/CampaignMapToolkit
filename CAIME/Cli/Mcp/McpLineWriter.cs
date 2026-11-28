using System;
using System.IO;
using System.Text;

namespace CAIME
{
    internal sealed class McpLineWriter : TextWriter
    {
        private readonly StringBuilder _all  = new StringBuilder();
        private readonly StringBuilder _line = new StringBuilder();
        private readonly Action<string> _onLine;

        public McpLineWriter(Action<string> onLine)
        {
            _onLine = onLine;
        }

        public override Encoding Encoding => Encoding.UTF8;

        public override void Write(char value)
        {
            _all.Append(value);

            if (value != '\n')
            {
                _line.Append(value);
                return;
            }

            EmitLine();
        }

        public override string ToString()
        {
            return _all.ToString();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _line.Length > 0)
            {
                EmitLine();
            }

            base.Dispose(disposing);
        }

        private void EmitLine()
        {
            var line = _line.ToString().TrimEnd('\r');
            _line.Clear();

            if (line.Length > 0)
            {
                _onLine?.Invoke(line);
            }
        }
    }
}
