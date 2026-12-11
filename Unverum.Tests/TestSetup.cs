using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Unverum;

namespace Unverum.Tests
{
    /// <summary>Gives every test a headless logger whose lines can be inspected.</summary>
    public static class TestLog
    {
        public static readonly ConcurrentQueue<(string Text, LoggerType Type)> Lines = new();

        [ModuleInitializer]
        internal static void Init()
        {
            var logger = new Logger(null);
            logger.LineWritten += (text, type) => Lines.Enqueue((text, type));
            Global.logger = logger;
        }
    }
}
