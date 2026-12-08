using System;
using System.Collections.Generic;
using CoreEngine;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;

namespace CloudberryKingdom
{
    internal static class ControllerPrompts
    {
        private enum Layout { Xbox, PlayStation, Switch }

        // FNA exposes physical south/east/west/north as XNA A/B/X/Y on every controller.
        private static readonly string[] Slots = { "Xbox_A", "Xbox_B", "Xbox_X", "Xbox_Y", "Xbox_LB", "Xbox_RB" };
        private static readonly string[] XboxLabels = { "A", "B", "X", "Y", "LB", "RB" };
        private static readonly string[] PlayStationLabels = { "×", "○", "□", "△", "L1", "R1" };
        private static readonly string[] SwitchLabels = { "B", "A", "Y", "X", "L", "R" };
        private static readonly Color[] XboxColors = { new(146, 225, 125), new(255, 133, 132), new(122, 202, 255), new(255, 218, 118) };
        private static readonly Color[] PlayStationColors = { new(149, 188, 255), new(255, 162, 168), new(235, 171, 238), new(137, 226, 197) };
        private static readonly Dictionary<Layout, Texture2D[]> Textures = new();
        private static CoreTexture[] slots;
        private static Layout? currentLayout;
        private static int activePlayer = -1;

        internal static void Update(GamePadState[] current, GamePadState[] previous)
        {
            if (activePlayer < 0 || !current[activePlayer].IsConnected)
                activePlayer = Array.FindIndex(current, pad => pad.IsConnected);

            for (int player = 0; player < current.Length; player++)
            {
                if (current[player].IsConnected && Used(current[player], previous[player]))
                {
                    activePlayer = player;
                    ButtonCheck.ControllerInUse = true;
                    ButtonCheck.MouseInUse = false;
                }
            }

            if (activePlayer >= 0)
                Refresh(GamePad.GetGUIDEXT((PlayerIndex)activePlayer));
        }

        private static bool Used(GamePadState current, GamePadState previous) =>
            current.Buttons != previous.Buttons ||
            current.DPad != previous.DPad ||
            CrossedThreshold(current.Triggers.Left, previous.Triggers.Left) ||
            CrossedThreshold(current.Triggers.Right, previous.Triggers.Right) ||
            CrossedThreshold(current.ThumbSticks.Left.LengthSquared(), previous.ThumbSticks.Left.LengthSquared()) ||
            CrossedThreshold(current.ThumbSticks.Right.LengthSquared(), previous.ThumbSticks.Right.LengthSquared());

        private static bool CrossedThreshold(float current, float previous) => current > .5f && previous <= .5f;

        private static Layout LayoutForGuid(string guid)
        {
            // FNA 26.12 stores the USB vendor and product as little-endian hex.
            if (guid?.StartsWith("4c05", StringComparison.OrdinalIgnoreCase) == true)
                return Layout.PlayStation;
            if (guid?.StartsWith("7e05", StringComparison.OrdinalIgnoreCase) == true)
                return Layout.Switch;
            return Layout.Xbox;
        }

        private static void Refresh(string guid)
        {
            var layout = LayoutForGuid(guid);
            if (currentLayout == layout || Tools.TextureWad == null || Tools.Device == null)
                return;

            if (slots == null)
            {
                var aliases = Array.ConvertAll(Slots, Tools.TextureWad._FindByName);
                for (int i = 0; i < aliases.Length; i++)
                {
                    if (aliases[i] == null || aliases[i].FromPacked ||
                        !string.Equals(aliases[i].Name, Slots[i], StringComparison.OrdinalIgnoreCase))
                        return;
                }
                slots = aliases;
            }

            if (!Textures.TryGetValue(layout, out var textures))
            {
                var labels = layout switch
                {
                    Layout.PlayStation => PlayStationLabels,
                    Layout.Switch => SwitchLabels,
                    _ => XboxLabels,
                };
                textures = new Texture2D[labels.Length];
                for (int i = 0; i < labels.Length; i++)
                    textures[i] = DrawTexture(labels[i], i >= 4, Ink(layout, i));
                Textures.Add(layout, textures);
            }

            // Existing text and quads retain these texture objects, including prompts already on screen.
            for (int i = 0; i < slots.Length; i++)
                slots[i].Tex = textures[i];
            currentLayout = layout;
        }

        private static Color Ink(Layout layout, int index) => (layout, index < 4) switch
        {
            (Layout.Xbox, true) => XboxColors[index],
            (Layout.PlayStation, true) => PlayStationColors[index],
            _ => new Color(238, 244, 254),
        };

        private static Texture2D DrawTexture(string label, bool shoulder, Color ink)
        {
            const int Size = 96;
            var pixels = new Color[Size * Size];
            for (int y = 0; y < Size; y++)
            for (int x = 0; x < Size; x++)
            {
                var point = new Vector2(x + .5f, y + .5f) - new Vector2(Size / 2f);
                float distance = shoulder
                    ? RoundedRectangle(point, new Vector2(44, 28), 12)
                    : point.Length() - 43;
                float rim = Coverage(MathF.Abs(distance + 1.25f) - 1.25f);
                float fill = Coverage(distance);
                float stroke = Coverage(LabelDistance(point, label) - 2.7f);
                var background = Color.Lerp(new Color(27, 33, 47), new Color(111, 126, 150), rim);
                pixels[y * Size + x] = new Color(Color.Lerp(background, ink, stroke).ToVector4() * fill);
            }
            var texture = new Texture2D(Tools.Device, Size, Size);
            texture.SetData(pixels);
            return texture;
        }

        private static float Coverage(float distance) => Math.Clamp(.5f - distance, 0, 1);

        private static float RoundedRectangle(Vector2 point, Vector2 halfSize, float radius)
        {
            var edge = new Vector2(MathF.Abs(point.X), MathF.Abs(point.Y)) - halfSize + new Vector2(radius);
            return Vector2.Max(edge, Vector2.Zero).Length() + MathF.Min(0, MathF.Max(edge.X, edge.Y)) - radius;
        }

        private static readonly Dictionary<char, Vector2[][]> Strokes = new()
        {
            ['A'] = new[] { Path(-12, 16, 0, -16, 12, 16), Path(-8, 6, 8, 6) },
            ['B'] = new[] { Path(-10, 16, -10, -16, 3, -16, 10, -11, 10, -5, 3, 0, -10, 0),
                            Path(3, 0, 11, 5, 11, 11, 5, 16, -10, 16) },
            ['L'] = new[] { Path(-9, -16, -9, 16, 11, 16) },
            ['R'] = new[] { Path(-10, 16, -10, -16, 4, -16, 10, -11, 10, -5, 4, 0, -10, 0),
                            Path(0, 0, 11, 16) },
            ['1'] = new[] { Path(-6, -10, 1, -16, 1, 16), Path(-7, 16, 9, 16) },
            ['X'] = new[] { Path(-11, -16, 11, 16), Path(11, -16, -11, 16) },
            ['Y'] = new[] { Path(-12, -16, 0, 0, 12, -16), Path(0, 0, 0, 16) },
            ['×'] = new[] { Path(-13, -13, 13, 13), Path(13, -13, -13, 13) },
            ['□'] = new[] { Path(-14, -14, 14, -14, 14, 14, -14, 14, -14, -14) },
            ['△'] = new[] { Path(0, -17, 17, 13, -17, 13, 0, -17) },
        };

        private static Vector2[] Path(params int[] coordinates)
        {
            var points = new Vector2[coordinates.Length / 2];
            for (int i = 0; i < points.Length; i++)
                points[i] = new Vector2(coordinates[2 * i], coordinates[2 * i + 1]);
            return points;
        }

        private static float LabelDistance(Vector2 point, string label)
        {
            if (label == "○")
                return MathF.Abs(point.Length() - 16);

            float distance = float.MaxValue;
            for (int i = 0; i < label.Length; i++)
            {
                var position = point - new Vector2((i * 2 - label.Length + 1) * 14, 0);
                foreach (var path in Strokes[label[i]])
                for (int j = 1; j < path.Length; j++)
                {
                    var line = path[j] - path[j - 1];
                    var offset = position - path[j - 1];
                    float t = Math.Clamp(Vector2.Dot(offset, line) / line.LengthSquared(), 0, 1);
                    distance = MathF.Min(distance, (offset - t * line).Length());
                }
            }
            return distance;
        }
    }
}
