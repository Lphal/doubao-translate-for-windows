namespace System
{
    public readonly struct Index
    {
        private readonly int value;
        public Index(int value, bool fromEnd = false) { if (value < 0) throw new ArgumentOutOfRangeException(nameof(value)); this.value = fromEnd ? ~value : value; }
        public static Index Start => new Index(0);
        public static Index End => new Index(0, true);
        public int GetOffset(int length) => value < 0 ? length + ~value : value;
        public static implicit operator Index(int value) => new Index(value);
    }
    public readonly struct Range
    {
        public Index Start { get; }
        public Index End { get; }
        public Range(Index start, Index end) { Start = start; End = end; }
        public static Range StartAt(Index start) => new Range(start, Index.End);
        public static Range EndAt(Index end) => new Range(Index.Start, end);
        public static Range All => new Range(Index.Start, Index.End);
        public (int Offset, int Length) GetOffsetAndLength(int length) { int start = Start.GetOffset(length), end = End.GetOffset(length); if ((uint)end > (uint)length || (uint)start > (uint)end) throw new ArgumentOutOfRangeException(nameof(length)); return (start, end - start); }
    }
}
