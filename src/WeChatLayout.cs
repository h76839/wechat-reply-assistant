using System.Drawing;

namespace WeChatReplyAssistant;

public readonly record struct DetectedLayout(int? Sidebar, int? Header, int? Input)
{
    public string Source => (Sidebar.HasValue, Header.HasValue, Input.HasValue) switch
    {
        (true, true, true) => "自动",
        (false, false, false) => "手动尺寸",
        _ => "自动与备用尺寸"
    };
}

public static class WeChatLayout
{
    public static DetectedLayout Detect(Bitmap image, double scale)
    {
        var sidebar = FindSidebar(image, scale);
        if (sidebar is not int left) return default;

        int headerStart = (int)(46 * scale), headerEnd = (int)(128 * scale);
        var header = FindHorizontalEdge(image, left, scale, headerStart, headerEnd, editor: false);
        int editorStart = Math.Max((header ?? (int)(90 * scale)) + (int)(135 * scale), image.Height - (int)(450 * scale));
        var editor = FindHorizontalEdge(image, left, scale, editorStart, image.Height - (int)(75 * scale), editor: true);
        return new(left, header, editor.HasValue ? image.Height - editor.Value : null);
    }

    private static int? FindSidebar(Bitmap image, double scale)
    {
        int distance = Math.Max(2, (int)(4 * scale));
        int end = Math.Min((int)(640 * scale), image.Width - (int)(300 * scale));
        int? bestX = null;
        int bestScore = 0;
        for (int x = (int)(170 * scale); x <= end; x++)
        {
            int matchingRows = 0, strength = 0, sharpness = 0;
            for (int row = 0; row < 18; row++)
            {
                int y = image.Height * (row + 5) / 27;
                var left = image.GetPixel(x - distance, y);
                var right = image.GetPixel(x + distance, y);
                int difference = Brightness(right) - Brightness(left);
                if (!NeutralLight(right) || difference < 7) continue;
                matchingRows++;
                strength += Math.Min(difference, 35);
                sharpness += Math.Clamp(Brightness(image.GetPixel(x, y)) - Brightness(image.GetPixel(x - 1, y)), 0, 35);
            }
            if (matchingRows < 13) continue;
            int score = matchingRows * 100 + strength + sharpness;
            if (score > bestScore) { bestX = x; bestScore = score; }
        }
        return bestX;
    }

    private static int? FindHorizontalEdge(Bitmap image, int sidebar, double scale, int start, int end, bool editor)
    {
        int distance = Math.Max(3, (int)(5 * scale));
        int? bestY = null;
        int bestScore = 0;
        int? firstHeaderEdge = null;
        for (int y = Math.Max(distance, start); y <= Math.Min(end, image.Height - distance - 1); y++)
        {
            // A pinned notice can add another, stronger divider below the actual title.
            if (firstHeaderEdge is int first && y > first + distance * 2) break;
            int matches = 0, edgeMatches = 0, strength = 0;
            for (int column = 0; column < 12; column++)
            {
                int x = sidebar + (editor
                    ? (image.Width - sidebar) * (column * 4 + 2) / 48
                    : (image.Width - sidebar) * (column + 3) / 18);
                var above = image.GetPixel(x, y - distance);
                var current = image.GetPixel(x, y);
                var below = image.GetPixel(x, y + distance);
                if (!NeutralLight(current) || (editor && !NeutralLight(below))) continue;
                if (!NeutralLight(above))
                {
                    // A clipped message can sit directly above the editor. Sample the
                    // chat side immediately before the divider when that pixel is clear.
                    if (!editor || Brightness(below) - Brightness(current) < 3) continue;
                    above = image.GetPixel(x, y - 1);
                    if (!NeutralLight(above)) continue;
                }
                int higher = Brightness(above), lower = Brightness(below), edge = Brightness(current);
                int preceding = Brightness(image.GetPixel(x, y - 1));
                int step = Math.Abs(edge - preceding);
                // Messages can begin directly beneath the title separator. A dark step
                // from the light header still counts even if content obscures the far side.
                int border = editor ? Math.Min(higher, lower) - edge : Math.Min(higher, preceding) - edge;
                // A distant sample may land on the divider several rows early. A surface
                // transition needs a step at this row, while a thin line is dark here.
                int transition = step >= 2 && NeutralLight(below) ? (editor ? lower - higher : Math.Abs(lower - higher)) : 0;
                int contrast = Math.Max(border, transition);
                if (contrast < 3) continue;
                matches++;
                if (column is < 2 or >= 10) edgeMatches++;
                // The exact line or surface transition wins over neighboring rows.
                strength += Math.Min(contrast, 28) + Math.Min(step, 28);
            }
            if (matches < 9 && (!editor || matches < 6 || edgeMatches < 3)) continue;
            if (!editor) firstHeaderEdge ??= y;
            int score = matches * 80 + strength;
            if (score > bestScore) { bestY = y; bestScore = score; }
        }
        return bestY;
    }

    private static int Brightness(Color color) => (color.R + color.G + color.B) / 3;
    private static bool NeutralLight(Color color) => Brightness(color) >= 215 &&
        Math.Max(color.R, Math.Max(color.G, color.B)) - Math.Min(color.R, Math.Min(color.G, color.B)) <= 12;
}
