namespace CAIME
{
    /// <summary>
    /// The hexes to add to each side of a map, or to take away where a side is negative.
    /// </summary>
    public readonly struct MapPadding
    {
        public int Left     { get; }
        public int Right    { get; }
        public int Top      { get; }
        public int Bottom   { get; }

        public MapPadding(int left, int right, int top, int bottom)
        {
            Left    = left;
            Right   = right;
            Top     = top;
            Bottom  = bottom;
        }

        public bool IsNone => Left == 0 && Right == 0 && Top == 0 && Bottom == 0;

        public long NewWidth(uint width)    => width + (long)Left + Right;

        public long NewHeight(uint height)  => height + (long)Top + Bottom;

        /// <summary>
        /// Why this padding cannot be applied to a map of the given size, or null when it can.
        /// </summary>
        public string Problem(uint width, uint height)
        {
            // map.hex's hexes are flat-topped, and every odd column sits half a hex off its
            // neighbours. Moving the map by an odd number of columns would swap which columns
            // are raised, and so which hexes touch: the map would come out sheared.
            if (Left % 2 != 0 || Right % 2 != 0)
            {
                return "Left and right padding must be even numbers. Hex columns alternate up and down, " +
                       "so moving the map by an odd number of columns would distort it.";
            }

            if (NewWidth(width) <= 0)
            {
                return "The padding would leave the map with no columns.";
            }

            if (NewWidth(width) % 2 != 0)
            {
                return "The map's width must be an even number.";
            }

            if (NewHeight(height) <= 0)
            {
                return "The padding would leave the map with no rows.";
            }

            return null;
        }
    }
}
