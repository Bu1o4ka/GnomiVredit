using DotAndGame.Shared;
using Cell = DotAndGame.Shared.Cell;

namespace DotAndGame.Graphics;

public sealed class GameFieldDrawable : IDrawable
{
    public BoardTile[] Board { get; set; } = [];
    public Cell? AnimatedCell { get; set; }
    public float RevealProgress { get; set; } = 1;
    public bool FlippedPreview { get; set; }
    public bool DeadEndPreview { get; set; }
    public Exits? Preview { get; set; }
    private RectF _bounds;
    private float _cellSize;
    private int _left;
    private int _top;
    private int _columns;
    private int _rows;

    public bool TryGetCell(PointF point, out Cell cell)
    {
        cell = default;
        if (_cellSize <= 0)
            return false;
        int column = (int)MathF.Floor((point.X - _bounds.Left) / _cellSize);
        int row = (int)MathF.Floor((point.Y - _bounds.Top) / _cellSize);
        if (column < 0 || row < 0 || column >= _columns || row >= _rows)
            return false;
        cell = new Cell(_left + column, _top + row);
        return true;
    }

    public void Draw(ICanvas canvas, RectF dirtyRect)
    {
        canvas.FillColor = Color.FromArgb("#202720");
        canvas.FillRectangle(dirtyRect);
        if (Board.Length == 0)
            return;

        _left = Board.Min(tile => tile.Cell.X) - 1;
        _top = Board.Min(tile => tile.Cell.Y) - 1;
        _columns = Board.Max(tile => tile.Cell.X) - _left + 2;
        _rows = Board.Max(tile => tile.Cell.Y) - _top + 2;
        float fieldHeight = dirtyRect.Height - (Preview.HasValue ? 64 : 0);
        _cellSize = MathF.Min((dirtyRect.Width - 12) / _columns, (fieldHeight - 12) / _rows);
        if (_cellSize < 1)
            return;
        float width = _columns * _cellSize;
        float height = _rows * _cellSize;
        _bounds = new RectF(dirtyRect.Left + (dirtyRect.Width - width) / 2,
            dirtyRect.Top + (fieldHeight - height) / 2, width, height);
        canvas.StrokeColor = Color.FromArgb("#4A5549");
        canvas.StrokeSize = 1;
        for (int i = 0; i <= _columns; i++)
            canvas.DrawLine(_bounds.Left + i * _cellSize, _bounds.Top, _bounds.Left + i * _cellSize, _bounds.Bottom);
        for (int i = 0; i <= _rows; i++)
            canvas.DrawLine(_bounds.Left, _bounds.Top + i * _cellSize, _bounds.Right, _bounds.Top + i * _cellSize);

        foreach (BoardTile tile in Board)
        {
            var rect = new RectF(_bounds.Left + (tile.Cell.X - _left) * _cellSize,
                _bounds.Top + (tile.Cell.Y - _top) * _cellSize, _cellSize, _cellSize);
            DrawTile(canvas, rect, tile, AnimatedCell == tile.Cell ? RevealProgress : 1);
        }
        if (Preview is { } preview)
        {
            canvas.FontColor = Color.FromArgb("#ECE9D9");
            canvas.FontSize = 13;
            canvas.DrawString("Выбранный тоннель", 10, dirtyRect.Bottom - 64, dirtyRect.Width - 72, 64,
                HorizontalAlignment.Right, VerticalAlignment.Center);
            DrawTile(canvas, new RectF(dirtyRect.Right - 56, dirtyRect.Bottom - 58, 48, 48),
                new BoardTile(default, BoardKind.Tunnel, FlippedPreview ? Tunnels.Flip(preview) : preview, DeadEndPreview), 1);
        }
    }

    private static void DrawTile(ICanvas canvas, RectF rect, BoardTile tile, float progress)
    {
        canvas.Alpha = progress;
        canvas.FillColor = Color.FromArgb(tile.Kind switch
        {
            BoardKind.Entrance => "#365D4C",
            BoardKind.HiddenGoal => "#313D32",
            BoardKind.Rock => "#535B51",
            BoardKind.Gold => "#836526",
            _ => "#604838"
        });
        canvas.FillRectangle(rect.Left + 1, rect.Top + 1, rect.Width - 2, rect.Height - 2);
        canvas.StrokeColor = Color.FromArgb(tile.Kind == BoardKind.Gold ? "#FFE28C" : "#E7C39A");
        canvas.StrokeSize = MathF.Max(2, rect.Width * 0.15f);
        float centerX = rect.Center.X;
        float centerY = rect.Center.Y;
        float length = rect.Width / 2;
        foreach (Exits direction in Tunnels.Directions)
        {
            if (!tile.Exits.HasFlag(direction))
                continue;
            Cell delta = new Cell(0, 0).Step(direction);
            float end = tile.DeadEnd ? length * 0.43f : 0;
            canvas.DrawLine(centerX + delta.X * length, centerY + delta.Y * length,
                centerX + delta.X * end, centerY + delta.Y * end);
        }

        string symbol = tile.Kind switch
        {
            BoardKind.HiddenGoal => "?",
            BoardKind.Entrance => "В",
            BoardKind.Gold => "◆",
            BoardKind.Rock => "●",
            _ => ""
        };
        if (symbol.Length > 0)
        {
            canvas.FillColor = Color.FromArgb(tile.Kind == BoardKind.Gold ? "#392D17" : "#273129");
            canvas.FillCircle(centerX, centerY, rect.Width * 0.23f);
            canvas.FontColor = Color.FromArgb(tile.Kind == BoardKind.Gold ? "#FFE28C" : "#F5E9D4");
            canvas.FontSize = rect.Width * 0.31f;
            canvas.DrawString(symbol, rect.X, rect.Y, rect.Width, rect.Height,
                HorizontalAlignment.Center, VerticalAlignment.Center);
        }
        canvas.Alpha = 1;
    }
}
