using System;
using System.Collections.Generic;
using System.Linq;

namespace Midna;

internal enum Side { Left, Right, Top, Bottom }

internal abstract class TileNode
{
    internal TileSplit? Parent;
    /// <summary>Weight among its siblings; only the ratio between siblings matters.</summary>
    internal double Share = 1;
    /// <summary>Where the last <see cref="TileTree.Arrange"/> put it; empty while nothing in it is on screen.</summary>
    internal Native.Rect Bounds;
    internal abstract bool Present { get; }
    /// <summary>The smallest size its windows accept, learned from windows that refused a smaller slot.</summary>
    internal abstract (int Width, int Height) Minimum(int gap);
}

/// <summary>One window's place. A minimized or hidden window keeps it, so coming back puts every window where it was.</summary>
internal sealed class Tile(nint window) : TileNode
{
    internal nint Window { get; } = window;
    internal bool Away, Fullscreen;
    internal int MinWidth, MinHeight;
    internal override bool Present => !Away;
    internal override (int, int) Minimum(int gap) => (MinWidth, MinHeight);
}

internal sealed class TileSplit(bool vertical) : TileNode
{
    /// <summary>Stacks its children top to bottom instead of side by side.</summary>
    internal bool Vertical = vertical;
    internal readonly List<TileNode> Children = [];
    internal override bool Present => Children.Exists(child => child.Present);

    internal override (int, int) Minimum(int gap)
    {
        int along = 0, across = 0, count = 0;
        foreach (var child in Children)
        {
            if (!child.Present) continue;
            var (width, height) = child.Minimum(gap);
            along += Vertical ? height : width;
            across = Math.Max(across, Vertical ? width : height);
            count++;
        }
        along += Math.Max(0, count - 1) * gap;
        return Vertical ? (across, along) : (along, across);
    }
}

/// <summary>The arrangement of one display in one space: nested rows and columns that fill the area without overlap.</summary>
internal sealed class TileTree
{
    internal TileSplit Root = new(false);

    internal IEnumerable<Tile> Tiles => Walk(Root);
    internal Tile? Find(nint window) => Tiles.FirstOrDefault(tile => tile.Window == window);

    private static IEnumerable<Tile> Walk(TileNode node) =>
        node is Tile tile ? [tile] : ((TileSplit)node).Children.SelectMany(Walk);

    internal void Arrange(Native.Rect area, int gap)
    {
        foreach (var tile in Tiles) tile.Bounds = default;
        if (Root.Present) Arrange(Root, area, gap);
    }

    private static void Arrange(TileNode node, Native.Rect area, int gap)
    {
        node.Bounds = area;
        if (node is not TileSplit split) return;
        var shown = split.Children.FindAll(child => child.Present);
        foreach (var child in split.Children) if (!child.Present) child.Bounds = default;
        // Windows that are too wide to stand side by side are stacked when that fits, and the other way round.
        if (shown.Count > 1 && !Fits(shown, area, gap, split.Vertical) && Fits(shown, area, gap, !split.Vertical)) split.Vertical = !split.Vertical;
        int start = split.Vertical ? area.Top : area.Left, length = (split.Vertical ? area.Height : area.Width) - gap * (shown.Count - 1);
        var sizes = Sizes(shown, length, gap, split.Vertical);
        double edge = start;
        for (int index = 0; index < shown.Count; index++)
        {
            int from = (int)Math.Round(edge), to = (int)Math.Round(edge + sizes[index]);
            Arrange(shown[index], split.Vertical ? new(area.Left, from, area.Right, to) : new(from, area.Top, to, area.Bottom), gap);
            edge += sizes[index] + gap;
        }
    }

    /// <summary>Whether every window gets the size it needs in rows (vertical) or in columns.</summary>
    private static bool Fits(List<TileNode> shown, Native.Rect area, int gap, bool vertical)
    {
        int along = gap * (shown.Count - 1), across = 0;
        foreach (var child in shown)
        {
            var (width, height) = child.Minimum(gap);
            along += vertical ? height : width;
            across = Math.Max(across, vertical ? width : height);
        }
        return along <= (vertical ? area.Height : area.Width) && across <= (vertical ? area.Width : area.Height);
    }

    /// <summary>Divides the length by share, first giving every child the minimum its windows insist on.</summary>
    private static double[] Sizes(List<TileNode> shown, double length, int gap, bool vertical)
    {
        var sizes = new double[shown.Count];
        var minimums = shown.Select(child => { var (width, height) = child.Minimum(gap); return (double)(vertical ? height : width); }).ToArray();
        if (minimums.Sum() > length) Array.Clear(minimums); // They cannot all fit: overlap evenly rather than starve one.
        var held = new bool[shown.Count];
        for (bool again = true; again;)
        {
            again = false;
            double left = length, total = 0;
            for (int index = 0; index < sizes.Length; index++)
                if (held[index]) left -= minimums[index];
                else total += shown[index].Share;
            for (int index = 0; index < sizes.Length; index++)
            {
                if (held[index]) continue;
                sizes[index] = left * shown[index].Share / total;
                if (sizes[index] >= minimums[index]) continue;
                sizes[index] = minimums[index];
                held[index] = again = true;
            }
        }
        return sizes;
    }

    /// <summary>
    /// Gives a new window a place: an equal share next to <paramref name="near"/> while the row or column has room,
    /// otherwise half of that window's own place.
    /// </summary>
    internal void Add(Tile tile, Tile? near, int minWidth, int minHeight)
    {
        near ??= Tiles.LastOrDefault(item => item.Present) ?? Tiles.LastOrDefault();
        if (near?.Parent is not { } row) { Insert(Root, Root.Children.Count, tile, Average(Root)); return; }
        int shown = row.Children.Count(child => child.Present);
        int length = row.Vertical ? row.Bounds.Height : row.Bounds.Width;
        if (length == 0 || length / (shown + 1) >= (row.Vertical ? minHeight : minWidth))
            Insert(row, row.Children.IndexOf(near) + 1, tile, Average(row));
        else Split(tile, near, near.Bounds.Width >= near.Bounds.Height ? Side.Right : Side.Bottom);
    }

    /// <summary>Takes half of <paramref name="target"/>'s place on one side, leaving every other window where it is.</summary>
    internal void Split(Tile tile, Tile target, Side side)
    {
        bool vertical = side is Side.Top or Side.Bottom, before = side is Side.Left or Side.Top;
        var parent = target.Parent!;
        if (parent.Children.Count == 1) parent.Vertical = vertical;
        if (parent.Vertical == vertical)
        {
            target.Share /= 2;
            Insert(parent, parent.Children.IndexOf(target) + (before ? 0 : 1), tile, target.Share);
            return;
        }
        var split = new TileSplit(vertical) { Share = target.Share, Parent = parent };
        parent.Children[parent.Children.IndexOf(target)] = split;
        Insert(split, 0, target, 1);
        Insert(split, before ? 0 : 1, tile, 1);
    }

    /// <summary>Adds a full-height column or full-width row at the edge of the display.</summary>
    internal void AddAtEdge(Tile tile, Side side)
    {
        bool vertical = side is Side.Top or Side.Bottom, before = side is Side.Left or Side.Top;
        if (Root.Children.Count <= 1) Root.Vertical = vertical;
        else if (Root.Vertical != vertical)
        {
            var root = new TileSplit(vertical);
            Root.Share = 1;
            Root.Parent = root;
            root.Children.Add(Root);
            Root = root;
        }
        Insert(Root, before ? 0 : Root.Children.Count, tile, Average(Root));
    }

    internal void Remove(Tile tile)
    {
        if (tile.Parent is not { } parent) return;
        parent.Children.Remove(tile);
        tile.Parent = null;
        Tidy(parent);
    }

    /// <summary>Exchanges two places, also between displays. Each place keeps its size.</summary>
    internal static void Swap(Tile first, Tile second)
    {
        if (first == second || first.Parent is not { } a || second.Parent is not { } b) return;
        int at = a.Children.IndexOf(first), to = b.Children.IndexOf(second);
        a.Children[at] = second;
        b.Children[to] = first;
        (first.Parent, second.Parent) = (b, a);
        (first.Share, second.Share) = (second.Share, first.Share);
    }

    /// <summary>Moves one edge of a window's place by <paramref name="delta"/> pixels, taking the room from its neighbour.</summary>
    internal bool MoveEdge(Tile tile, Side side, int delta, int gap, int smallest)
    {
        bool vertical = side is Side.Top or Side.Bottom, before = side is Side.Left or Side.Top;
        int grow = before ? -delta : delta;
        for (TileNode node = tile; node.Parent is { } parent; node = parent)
        {
            if (parent.Vertical != vertical) continue;
            var shown = parent.Children.FindAll(child => child.Present);
            int at = shown.IndexOf(node), other = at + (before ? -1 : 1);
            if (at < 0 || other < 0 || other >= shown.Count) continue;
            // Settle the shares on what is on screen first, so a minimum size does not distort the change.
            foreach (var child in shown) child.Share = Math.Max(1, Length(child));
            int size = Length(node), room = Length(shown[other]);
            int least = Math.Min(smallest, Math.Min(size, room));
            grow = Math.Clamp(grow, least - size, room - least);
            node.Share = size + grow;
            shown[other].Share = room - grow;
            return grow != 0;

            int Length(TileNode child) => vertical ? child.Bounds.Height : child.Bounds.Width;
        }
        return false;
    }

    /// <summary>The nearest window in a direction, preferring the one that lines up best with this one.</summary>
    internal static Tile? Neighbour(Native.Rect from, IEnumerable<Tile> tiles, Side side)
    {
        Tile? best = null;
        double lowest = double.MaxValue;
        foreach (var tile in tiles)
        {
            var to = tile.Bounds;
            if (to.Width <= 0 || to == from) continue;
            bool vertical = side is Side.Top or Side.Bottom;
            int distance = side switch
            {
                Side.Left => from.Left - to.Right, Side.Right => to.Left - from.Right,
                Side.Top => from.Top - to.Bottom, _ => to.Top - from.Bottom
            };
            if (distance < -8) continue;
            int overlap = vertical ? Math.Min(from.Right, to.Right) - Math.Max(from.Left, to.Left)
                : Math.Min(from.Bottom, to.Bottom) - Math.Max(from.Top, to.Top);
            double score = distance - Math.Min(overlap, 0) * 4.0 - overlap / 10000.0;
            if (score < lowest) (lowest, best) = (score, tile);
        }
        return best;
    }

    /// <summary>
    /// Reads an arrangement back from where windows already are, so taking over a tiled desktop moves nothing.
    /// Returns null when the windows overlap or leave more than a sliver uncovered.
    /// </summary>
    internal static TileTree? Read(IReadOnlyList<(nint Window, Native.Rect Bounds)> windows, Native.Rect area, int gap, int tolerance)
    {
        if (windows.Count == 0 || Read(windows, gap) is not { } node) return null;
        var tree = new TileTree();
        if (node is TileSplit split) tree.Root = split;
        else tree.Insert(tree.Root, 0, node, 1);
        tree.Arrange(area, gap);
        foreach (var (window, bounds) in windows)
        {
            var place = tree.Find(window)!.Bounds;
            if (Math.Abs(place.Left - bounds.Left) > tolerance || Math.Abs(place.Top - bounds.Top) > tolerance ||
                Math.Abs(place.Right - bounds.Right) > tolerance || Math.Abs(place.Bottom - bounds.Bottom) > tolerance) return null;
        }
        return tree;
    }

    private static TileNode? Read(IReadOnlyList<(nint Window, Native.Rect Bounds)> windows, int gap)
    {
        if (windows.Count == 1) return new Tile(windows[0].Window);
        foreach (bool vertical in new[] { false, true })
        {
            var sorted = windows.OrderBy(item => From(item.Bounds)).ToList();
            var groups = new List<List<(nint Window, Native.Rect Bounds)>> { new() { sorted[0] } };
            int reach = To(sorted[0].Bounds);
            foreach (var item in sorted.Skip(1))
            {
                if (From(item.Bounds) >= reach - 2) groups.Add([]);
                groups[^1].Add(item);
                reach = Math.Max(reach, To(item.Bounds));
            }
            if (groups.Count < 2) continue;
            var split = new TileSplit(vertical);
            foreach (var group in groups)
            {
                if (Read(group, gap) is not { } child) return null;
                child.Parent = split;
                child.Share = Math.Max(1, group.Max(item => To(item.Bounds)) - group.Min(item => From(item.Bounds)));
                split.Children.Add(child);
            }
            return split;

            int From(Native.Rect bounds) => vertical ? bounds.Top : bounds.Left;
            int To(Native.Rect bounds) => vertical ? bounds.Bottom : bounds.Right;
        }
        return null;
    }

    /// <summary>A separate copy to try a change on, such as the drop a drag would make.</summary>
    internal TileTree Copy()
    {
        return new TileTree { Root = (TileSplit)Copy(Root, null) };

        static TileNode Copy(TileNode node, TileSplit? parent)
        {
            if (node is Tile tile)
                return new Tile(tile.Window) { Parent = parent, Share = tile.Share, Away = tile.Away, Fullscreen = tile.Fullscreen,
                    MinWidth = tile.MinWidth, MinHeight = tile.MinHeight, Bounds = tile.Bounds };
            var from = (TileSplit)node;
            var split = new TileSplit(from.Vertical) { Parent = parent, Share = from.Share, Bounds = from.Bounds };
            foreach (var child in from.Children) split.Children.Add(Copy(child, split));
            return split;
        }
    }

    private void Insert(TileSplit parent, int index, TileNode node, double share)
    {
        node.Parent = parent;
        node.Share = share;
        parent.Children.Insert(index, node);
    }

    private static double Average(TileSplit split) =>
        split.Children.Where(child => child.Present).Select(child => child.Share).DefaultIfEmpty(
            split.Children.Select(child => child.Share).DefaultIfEmpty(1).Average()).Average();

    // A split with one child left gives its place to that child.
    private void Tidy(TileSplit split)
    {
        if (split.Parent is not { } parent)
        {
            if (split.Children is [TileSplit only]) { only.Parent = null; Root = only; }
            return;
        }
        if (split.Children.Count > 1) return;
        int index = parent.Children.IndexOf(split);
        if (split.Children.Count == 0) { parent.Children.RemoveAt(index); Tidy(parent); return; }
        var child = split.Children[0];
        child.Share = split.Share;
        child.Parent = parent;
        parent.Children[index] = child;
        // Merge a row that ends up directly inside a row, so its windows are siblings again.
        if (child is not TileSplit nested || nested.Vertical != parent.Vertical) return;
        double total = nested.Children.Sum(item => item.Share);
        parent.Children.RemoveAt(index);
        foreach (var item in nested.Children)
        {
            item.Share = child.Share * item.Share / total;
            item.Parent = parent;
            parent.Children.Insert(index++, item);
        }
    }
}
