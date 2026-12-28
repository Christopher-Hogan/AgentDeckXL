using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using static System.Drawing.StringAlignment;

static class Renderer
{
    const string White = "#FFFFFF", Gray = "#9CA3AF", Light = "#D1D5DB", Blue = "#93C5FD", Base = "#0B0F14",
        Green = "#22C55E", Amber = "#F59E0B", Red = "#EF4444", DarkRed = "#7F1D1D", Brown = "#1A1206";
    static readonly ImageCodecInfo Jpeg = ImageCodecInfo.GetImageEncoders().First(x => x.MimeType == "image/jpeg");
    static Color Col(string hex) => ColorTranslator.FromHtml(hex);
    static string Level(int v, int warn = 60, int bad = 85) => v >= bad ? Red : v >= warn ? Amber : Green;
    public static byte[] Encode(Tile t, bool device = false, bool pressed = false)
    {
        using var bmp = Draw(t, pressed);
        using var stream = new MemoryStream();
        if (device)
        {
            bmp.RotateFlip(RotateFlipType.Rotate180FlipNone);
            using var quality = new EncoderParameters(1);
            quality.Param[0] = new(System.Drawing.Imaging.Encoder.Quality, 92L);
            bmp.Save(stream, Jpeg, quality);
        }
        else bmp.Save(stream, ImageFormat.Png);
        return stream.ToArray();
    }
    public static void Preview(Tile[] tiles, string file)
    {
        using var sheet = new Bitmap(966, 494);
        using var g = Graphics.FromImage(sheet);
        g.Clear(Color.Black);
        for (int i = 0; i < 32; i++)
        {
            using var image = Draw(tiles[i]);
            g.DrawImageUnscaled(image, 22 + i % 8 * 118, 22 + i / 8 * 118);
        }
        sheet.Save(file, ImageFormat.Png);
    }
    // Shorten the display label only. The editor and session links keep the original name.
    internal static (string Top, string Bottom) ProjectLines(string name)
    {
        if (name.Length > 5 && name.EndsWith("-main", StringComparison.OrdinalIgnoreCase)) name = name[..^5];
        name = Regex.Replace(name, @"(?<=\p{Ll})(?=\p{Lu})|(?<=\p{Lu})(?=\p{Lu}\p{Ll})", " ");
        name = Regex.Replace(name, @"[\s_-]+", " ").Trim();
        if (name.Length == 0) return ("Project", "");
        int split = Enumerable.Range(0, name.Length).Where(i => name[i] == ' ')
            .DefaultIfEmpty(-1).MinBy(i => Math.Abs(2 * i + 1 - name.Length));
        if (split >= 0) return (name[..split], name[(split + 1)..]);
        if (name.Length <= 10) return (name, "");
        split = name.Length / 2;
        if (char.IsLowSurrogate(name[split])) split--;
        return (name[..split], name[split..]);
    }

    static void DrawSession(Graphics g, Tile t)
    {
        const string ink = "#080E18";
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.Clear(Col("#101925"));
        using var header = new SolidBrush(Col(t.Color));
        using var dark = new SolidBrush(Col(ink));
        using var fmt = (StringFormat)StringFormat.GenericTypographic.Clone();
        fmt.Alignment = fmt.LineAlignment = Center;
        fmt.FormatFlags = StringFormatFlags.NoWrap;
        fmt.Trimming = StringTrimming.EllipsisCharacter;
        void Label(string text, Brush brush, int max, int min, int x, int cy, int width)
        {
            for (float size = max; size >= min; size -= 0.5f)
            {
                using var font = new Font("Segoe UI", size, FontStyle.Bold, GraphicsUnit.Pixel);
                if (size > min && g.MeasureString(text, font, 1000, fmt).Width > width) continue;
                g.DrawString(text, font, brush, new RectangleF(x, cy - 21, width, 40), fmt);
                break;
            }
        }

        g.FillRectangle(header, 0, 0, 96, 24);
        bool agent = t.ParentProject.Length > 0;
        if (agent)
        {
            using var branch = new Pen(dark, 2) { LineJoin = LineJoin.Round };
            g.DrawLines(branch, new Point[] { new(6, 6), new(6, 13), new(16, 13) });
            g.DrawLines(branch, new Point[] { new(12, 9), new(16, 13), new(12, 17) });
            Label(t.Title, dark, 17, 12, 19, 12, 74);
        }
        else Label(t.Icon.ToUpperInvariant(), dark, 16, 12, 2, 12, 92);

        var (top, bottom) = ProjectLines(agent ? t.ParentProject : t.Title);
        if (bottom.Length == 0) Label(top, Brushes.White, 22, 13, 4, 48, 88);
        else
        {
            Label(top, Brushes.White, 19, 13, 4, 37, 88);
            Label(bottom, Brushes.White, 19, 13, 4, 58, 88);
        }

        // Pulse only the completion band, so names remain readable during the alert.
        string color = t.Value switch
        {
            "busy" => "#FFBA38",
            "ready" => t.Blink ? "#AAFFD5" : "#40E49C",
            _ => t.Blink ? "#FFB5C0" : "#FF7185"
        };
        using var band = new SolidBrush(Col(color));
        g.FillRectangle(band, 0, 72, 96, 24);
        switch (t.Value)
        {
            case "busy":
                g.FillPolygon(dark, new Point[] { new(7, 78), new(18, 84), new(7, 90) });
                break;
            case "ready":
                using (var check = new Pen(dark, 3) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                    g.DrawLines(check, new Point[] { new(6, 84), new(10, 88), new(17, 79) });
                break;
            case "stopped":
                g.FillRectangle(dark, 6, 78, 12, 12);
                break;
            default:
                g.FillRectangle(dark, 6, 78, 4, 12);
                g.FillRectangle(dark, 13, 78, 4, 12);
                break;
        }
        int divider = t.Sub.Length > 3 ? 60 : 53;
        Label(t.Sub, dark, 15, 10, 21, 84, divider - 22);
        Label(t.A < 0 ? "--" : t.A + "%", dark, 15, 10, divider, 84, 94 - divider);
    }

    static Bitmap Draw(Tile t, bool pressed = false)
    {
        if (t.Kind == "eq")
        {
            // The mural owns a shared GDI brush cache. Serialize just the drawing, never USB I/O.
            lock (muralLock) return Mural.RenderKey(t.Series.Split(',').Select(int.Parse).ToArray(), t.A, t.B, t.C, t.D);
        }
        var bmp = new Bitmap(96, 96, PixelFormat.Format24bppRgb);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAlias;
        g.Clear(Col(Base));
        void Fill(string color, float x, float y, float w, float h)
        {
            using var brush = new SolidBrush(Col(color)); g.FillRectangle(brush, x, y, w, h);
        }
        void Bar(int x, int y, int w, int h, double fraction, string color)
        {
            Fill("#1F2937", x, y, w, h); Fill(color, x, y, (float)(w * Math.Clamp(fraction, 0, 1)), h);
        }
        void Fit(string value, int max, int min, string color, int x, int y, int w, int h, bool bold = true,
            StringAlignment align = Center, bool wrap = false, StringAlignment vertical = Center, string face = "Segoe UI")
        {
            if (string.IsNullOrEmpty(value)) return;
            using var brush = new SolidBrush(Col(color));
            using var format = new StringFormat
            {
                Alignment = align,
                LineAlignment = vertical,
                Trimming = StringTrimming.EllipsisCharacter,
                FormatFlags = wrap ? StringFormatFlags.LineLimit : StringFormatFlags.NoWrap
            };
            for (int size = max; size >= min; size--)
            {
                using var font = new Font(face, size, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
                if (size > min)
                {
                    var measured = g.MeasureString(value, font, new SizeF(w, h), format, out int chars, out _);
                    if (chars < value.Length || measured.Height > h ||
                        (wrap && value.Split(' ').Any(s => g.MeasureString(s, font).Width > w))) continue;
                }
                g.DrawString(value, font, brush, new RectangleF(x, y, w, h), format);
                break;
            }
        }
        void Glyph(string code, string color = White)
        {
            if (code is "hand" or "spark") Fit(code == "hand" ? "✋" : "✨", 32, 32, color, 0, 2, 96, 58, false, face: "Segoe UI Emoji");
            else Fit(((char)Convert.ToInt32(code, 16)).ToString(), 36, 36, color, 0, 4, 96, 56, false, face: "Segoe Fluent Icons");
        }
        switch (t.Kind)
        {
            case "blank": g.Clear(Col("#050608")); break;
            case "input32":
                g.Clear(Col(t.A switch { 15 => "#075987", 25 => "#5934A4", _ => "#334155" }));
                if (t.A == 25)
                {
                    g.FillPolygon(Brushes.White, new Point[] {
                        new(51,7), new(68,7), new(52,26), new(65,26),
                        new(35,57), new(44,35), new(30,35) });
                }
                else if (t.A == 15)
                {
                    using var pen = new Pen(Color.White, 4) { LineJoin = LineJoin.Round };
                    g.DrawPolygon(pen, new Point[] { new(21,16), new(62,16), new(75,29), new(75,47), new(21,47) });
                    Fill(White, 29, 28, 34, 5);
                    for (int pin = 0; pin < 7; pin++) Fill(White, 30 + pin * 5, 33, 2, 5);
                }
                else Glyph("E7F4");
                string input = t.A switch { 15 => "DP", 25 => "TB", -1 => "…", _ => "?" };
                Fit($"32″ {input}", 24, 18, White, 0, 57, 96, 35);
                break;
            case "btn":
                var colors = Layout.Colors[t.Color];
                var rect = new Rectangle(0, 0, 96, 96);
                using (var grad = new LinearGradientBrush(rect, Col(colors[0]), Col(colors[1]), 45f)) g.FillRectangle(grad, rect);
                Glyph(t.Icon); Fit(t.Title, 19, 12, White, 1, 60, 94, 32); break;
            case "sess": DrawSession(g, t); break;
            case "act":
                Fit(t.Value, 22, 14, t.Color, 5, 3, 88, 64, true, Near, true, Near);
                Fit(t.Sub, 16, 12, t.Icon == "Subagent" ? Dashboard.AgentColor : t.Icon == "Codex" ? Dashboard.CodexColor : Dashboard.ClaudeColor, 5, 68, 88, 24, false, Near); break;
            case "stat":
                Fit(t.Title, 15, 11, Gray, 1, 2, 94, 22, false); Fit(t.Value, 36, 20, t.Color, 1, 22, 94, 46);
                Fit(t.Sub, 16, 12, Light, 1, 68, 94, 24, false); break;
            case "chart":
                Fit(t.Title, 15, 11, Gray, 1, 2, 94, 22, false); Fill("#1F2937", 6, 88, 84, 1);
                var values = t.Series.Split(',');
                var codex = t.Sub.Length == 0 ? null : t.Sub.Split(',');
                for (int i = 0; i < 6; i++)
                {
                    int hour = t.A + i, height = hour > t.B ? 3 : int.Parse(values[i]);
                    int x = 7 + 14 * i;
                    Fill(hour > t.B ? "#111827" : codex == null ? t.Color : Dashboard.ClaudeColor, x, 87 - height, 11, height);
                    if (codex != null && hour <= t.B) Fill(Dashboard.CodexColor, x, 87 - height, 11, Math.Min(height, int.Parse(codex[i])));
                    if (hour == t.B) Fill(White, x, 90, 11, 3);
                }
                break;
            case "clock":
                Fit(t.Value, 38, 26, White, 0, 0, 96, 46); Fit(t.Icon, 15, 15, Light, 0, 43, 96, 22, false);
                Fit(t.Sub, 17, 12, Blue, 1, 66, 94, 26); break;
            case "meet":
                g.Clear(Col(t.A == 2 ? DarkRed : t.A == 1 ? Brown : Base));
                if (t.Value == "") Fit("No meeting soon", 19, 13, Gray, 5, 5, 86, 86, false, wrap: true);
                else
                {
                    Fit(t.Value, 22, 15, White, 1, 0, 94, 28); Fit(t.Icon, 17, 12, t.A == 2 ? White : t.A == 1 ? Amber : Blue, 1, 27, 94, 24);
                    Fit(t.Sub, 15, 15, Light, 2, 51, 92, 42, false, Center, true, Near);
                }
                break;
            case "mic":
                g.Clear(Col(t.A == 1 ? DarkRed : t.A == 0 ? "#065F46" : "#111827")); Glyph(t.A == 0 ? "E720" : "EC54");
                Fit(t.A == 1 ? "MUTED" : t.A == 0 ? "LIVE" : "NO MIC", 20, 14, White, 1, 60, 94, 32); break;
            case "temp":
            case "sys":
                bool temp = t.Kind == "temp";
                for (int i = 0; i < 2; i++)
                {
                    int y = 3 + 45 * i, v = i == 0 ? t.A : t.B;
                    Fit(i == 0 ? "CPU" : temp ? "GPU" : "RAM", 16, 16, Light, 6, y, 44, 26, false, Near);
                    Fit(v < 0 ? "--" : v + (temp ? "°C" : "%"), 19, 14, White, 40, y, 51, 26, true, Far);
                    string color = temp ? ((HeatLevel)(i == 0 ? t.C : t.D)) switch
                    {
                        HeatLevel.Green => Green, HeatLevel.Yellow => Amber, HeatLevel.Red => Red, _ => Gray
                    } : Level(v);
                    Bar(7, y + 27, 82, 11, temp ? (v - 30) / 70.0 : v / 100.0, color);
                }
                break;
            case "present":
                if (t.A == 1) g.Clear(Col("#B45309"));
                Glyph("E95D", t.A == 1 ? White : Gray); Fit(t.A == 1 ? "PRESENTING" : "Present", 19, 12, t.A == 1 ? White : Light, 1, 60, 94, 32);
                break;
        }
        if (pressed) { using var pen = new Pen(Color.White, 6); g.DrawRectangle(pen, 3, 3, 90, 90); }
        return bmp;
    }
    static readonly object muralLock = new();
}
