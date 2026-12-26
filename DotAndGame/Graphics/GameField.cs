using DotAndGame.Shared;
using Cell = DotAndGame.Shared.Cell;

namespace DotAndGame.Graphics;

public sealed class GameField : AbsoluteLayout
{
    public const float CardAspect = 0.70f;
    private const float MarginSize = 6;
    private static readonly Color GridColor = Color.FromArgb("#4A5549");
    private BoardTile[] _board = [];
    private Rect _bounds;
    private double _cellWidth;
    private double _cellHeight;
    private int _left;
    private int _top;
    private int _columns;
    private int _rows;

    public GameField() => SizeChanged += (_, _) => Render();

    public void Show(BoardTile[] board, Cell? addedCell)
    {
        _board = board;
        Render(addedCell);
    }

    public bool TryGetCell(Point point, out Cell cell)
    {
        cell = default;
        if (_cellWidth <= 0 || !_bounds.Contains(point))
            return false;
        int column = (int)((point.X - _bounds.Left) / _cellWidth);
        int row = (int)((point.Y - _bounds.Top) / _cellHeight);
        if (column >= _columns || row >= _rows)
            return false;
        cell = new Cell(_left + column, _top + row);
        return true;
    }

    private void Render(Cell? addedCell = null)
    {
        Children.Clear();
        _cellWidth = 0;
        if (_board.Length == 0 || Width <= 2 * MarginSize || Height <= 2 * MarginSize)
            return;

        _left = _board.Min(tile => tile.Cell.X) - 1;
        _top = _board.Min(tile => tile.Cell.Y) - 1;
        _columns = _board.Max(tile => tile.Cell.X) - _left + 2;
        _rows = _board.Max(tile => tile.Cell.Y) - _top + 2;
        _cellHeight = Math.Min((Width - 2 * MarginSize) / (_columns * CardAspect),
            (Height - 2 * MarginSize) / _rows);
        _cellWidth = _cellHeight * CardAspect;
        double width = _columns * _cellWidth;
        double height = _rows * _cellHeight;
        _bounds = new Rect((Width - width) / 2, (Height - height) / 2, width, height);

        for (int column = 0; column <= _columns; column++)
            Place(new BoxView { Color = GridColor }, _bounds.Left + column * _cellWidth, _bounds.Top, 1, height);
        for (int row = 0; row <= _rows; row++)
            Place(new BoxView { Color = GridColor }, _bounds.Left, _bounds.Top + row * _cellHeight, width, 1);

        foreach (BoardTile tile in _board)
        {
            string? artwork = tile.Kind switch
            {
                BoardKind.Entrance => "entrance",
                BoardKind.HiddenGoal => "back_goal",
                _ => tile.Artwork
            };
            View card = artwork is null
                ? new Label { Text = tile.Kind switch
                    {
                        BoardKind.Gold => "◆",
                        BoardKind.Rock => "●",
                        _ => string.Concat(Tunnels.Directions.Where(exit => tile.Exits.HasFlag(exit))
                            .Select(exit => exit switch { Exits.North => "↑", Exits.East => "→", Exits.South => "↓", _ => "←" }))
                    },
                    FontSize = Math.Max(7, _cellWidth * 0.23),
                    BackgroundColor = Color.FromArgb(tile.DeadEnd ? "#44362E" : "#604838"),
                    HorizontalTextAlignment = TextAlignment.Center, VerticalTextAlignment = TextAlignment.Center }
                : new Image { Source = artwork + ".jpg", Aspect = Aspect.Fill, Rotation = tile.Flipped ? 180 : 0 };
            Place(card, _bounds.Left + (tile.Cell.X - _left) * _cellWidth + 0.5,
                _bounds.Top + (tile.Cell.Y - _top) * _cellHeight + 0.5, _cellWidth - 1, _cellHeight - 1);
            if (tile.Cell == addedCell)
            {
                card.Opacity = 0.2;
                _ = card.FadeToAsync(1, 320, Easing.CubicOut);
            }
        }
    }

    private void Place(View view, double x, double y, double width, double height)
    {
        view.InputTransparent = true;
        SetLayoutBounds((BindableObject)view, new Rect(x, y, width, height));
        Children.Add(view);
    }
}
