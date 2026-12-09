using System;
using System.Collections.Generic;
using System.Windows.Media;
using PsPad.App.Models;

namespace PsPad.App.Services
{
    public static class AnsiParser
    {
        private static readonly Color[] StandardPalette =
        {
            Color.FromRgb(12, 12, 12),    // 0 Black
            Color.FromRgb(197, 15, 31),   // 1 Red
            Color.FromRgb(19, 161, 14),   // 2 Green
            Color.FromRgb(193, 156, 0),   // 3 Yellow
            Color.FromRgb(0, 55, 218),    // 4 Blue
            Color.FromRgb(136, 23, 152),  // 5 Magenta
            Color.FromRgb(58, 150, 221),  // 6 Cyan
            Color.FromRgb(204, 204, 204), // 7 White
            Color.FromRgb(118, 118, 118), // 8 Bright Black
            Color.FromRgb(231, 72, 86),   // 9 Bright Red
            Color.FromRgb(22, 198, 12),   // 10 Bright Green
            Color.FromRgb(249, 241, 165), // 11 Bright Yellow
            Color.FromRgb(59, 120, 255),  // 12 Bright Blue
            Color.FromRgb(180, 0, 158),   // 13 Bright Magenta
            Color.FromRgb(97, 214, 214),  // 14 Bright Cyan
            Color.FromRgb(242, 242, 242)  // 15 Bright White
        };

        public static IReadOnlyList<AnsiSegment> Parse(string? input)
        {
            var result = new List<AnsiSegment>();
            if (string.IsNullOrEmpty(input))
            {
                return result;
            }

            Color? fg = null;
            Color? bg = null;
            bool bold = false;

            int idx = 0;
            while (idx < input!.Length)
            {
                var escIdx = input.IndexOf('\x1b', idx);
                if (escIdx < 0)
                {
                    result.Add(new AnsiSegment
                    {
                        Text = input.Substring(idx),
                        Foreground = fg,
                        Background = bg,
                        IsBold = bold
                    });
                    break;
                }

                if (escIdx > idx)
                {
                    result.Add(new AnsiSegment
                    {
                        Text = input.Substring(idx, escIdx - idx),
                        Foreground = fg,
                        Background = bg,
                        IsBold = bold
                    });
                }

                // Only parse CSI sequences: ESC [ ... <finalByte>
                if (escIdx + 1 < input.Length && input[escIdx + 1] == '[')
                {
                    int cursor = escIdx + 2;
                    while (cursor < input.Length && !(input[cursor] >= '@' && input[cursor] <= '~'))
                    {
                        cursor++;
                    }

                    if (cursor < input.Length)
                    {
                        char finalByte = input[cursor];
                        if (finalByte == 'm')
                        {
                            var paramText = input.Substring(escIdx + 2, cursor - (escIdx + 2));
                            ApplySgr(paramText, ref fg, ref bg, ref bold);
                        }
                        idx = cursor + 1;
                        continue;
                    }
                }

                // Unrecognized or incomplete ESC sequence: skip ESC
                idx = escIdx + 1;
            }

            return result;
        }

        private static void ApplySgr(string paramText, ref Color? fg, ref Color? bg, ref bool bold)
        {
            if (string.IsNullOrEmpty(paramText))
            {
                fg = null;
                bg = null;
                bold = false;
                return;
            }

            var parts = paramText.Split(';');
            for (int i = 0; i < parts.Length; i++)
            {
                if (!int.TryParse(parts[i], out int code))
                {
                    code = 0;
                }

                if (code == 0)
                {
                    fg = null;
                    bg = null;
                    bold = false;
                }
                else if (code == 1)
                {
                    bold = true;
                }
                else if (code == 22)
                {
                    bold = false;
                }
                else if (code >= 30 && code <= 37)
                {
                    fg = StandardPalette[(code - 30) + (bold ? 8 : 0)];
                }
                else if (code == 39)
                {
                    fg = null;
                }
                else if (code >= 40 && code <= 47)
                {
                    bg = StandardPalette[code - 40];
                }
                else if (code == 49)
                {
                    bg = null;
                }
                else if (code >= 90 && code <= 97)
                {
                    fg = StandardPalette[(code - 90) + 8];
                }
                else if (code >= 100 && code <= 107)
                {
                    bg = StandardPalette[(code - 100) + 8];
                }
                else if ((code == 38 || code == 48) && i + 1 < parts.Length)
                {
                    bool isFg = code == 38;
                    if (!int.TryParse(parts[i + 1], out int mode))
                    {
                        continue;
                    }

                    if (mode == 5 && i + 2 < parts.Length && int.TryParse(parts[i + 2], out int idx256))
                    {
                        var c = From256Color(idx256);
                        if (isFg) fg = c; else bg = c;
                        i += 2;
                    }
                    else if (mode == 2 && i + 4 < parts.Length &&
                             int.TryParse(parts[i + 2], out int r) &&
                             int.TryParse(parts[i + 3], out int g) &&
                             int.TryParse(parts[i + 4], out int b))
                    {
                        var c = Color.FromRgb(ClampByte(r), ClampByte(g), ClampByte(b));
                        if (isFg) fg = c; else bg = c;
                        i += 4;
                    }
                }
            }
        }

        private static Color From256Color(int index)
        {
            if (index < 0) index = 0;
            if (index < 16) return StandardPalette[index];
            if (index <= 231)
            {
                int n = index - 16;
                int r = (n / 36) % 6;
                int g = (n / 6) % 6;
                int b = n % 6;
                static byte Scale(int v) => (byte)(v == 0 ? 0 : 55 + v * 40);
                return Color.FromRgb(Scale(r), Scale(g), Scale(b));
            }
            if (index <= 255)
            {
                byte gray = (byte)(8 + (index - 232) * 10);
                return Color.FromRgb(gray, gray, gray);
            }
            return StandardPalette[7];
        }

        private static byte ClampByte(int v) => (byte)Math.Max(0, Math.Min(255, v));
    }
}
