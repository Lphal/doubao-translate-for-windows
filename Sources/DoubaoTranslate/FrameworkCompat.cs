using System;
using System.Diagnostics;
namespace DoubaoTranslate
{
    internal static class FrameworkCompat
    {
        public static TimeSpan GetElapsedTime(long start) => TimeSpan.FromSeconds((double)(Stopwatch.GetTimestamp() - start) / Stopwatch.Frequency);
        public static TimeSpan GetElapsedTime(long start, long end) => TimeSpan.FromSeconds((double)(end - start) / Stopwatch.Frequency);
        public static int RandomInt32(int min, int max)
        {
            uint range = (uint)(max - min), limit = uint.MaxValue - (uint.MaxValue % range);
            var bytes = new byte[4];
            using (var rng = System.Security.Cryptography.RandomNumberGenerator.Create())
            {
                uint value;
                do { rng.GetBytes(bytes); value = BitConverter.ToUInt32(bytes, 0); } while (value >= limit);
                return min + (int)(value % range);
            }
        }
        public static void MoveOverwrite(string source, string destination) { if (System.IO.File.Exists(destination)) System.IO.File.Delete(destination); System.IO.File.Move(source, destination); }
    }
}
