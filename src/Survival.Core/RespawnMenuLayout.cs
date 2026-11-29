using System;

namespace TarkovSurvival
{
    // Keep a large bedroll catalog inside the display, with the instructions and timeout always visible.
    public struct RespawnMenuLayout
    {
        public const float RowPitch = 44f;
        public const float HeaderHeight = 126f;
        public const float FooterHeight = 80f;
        public float Width { get; private set; }
        public float Height { get; private set; }
        public float ListHeight { get; private set; }
        public float ContentHeight { get; private set; }

        public static RespawnMenuLayout Fit(float screenWidth, float screenHeight, int rows)
        {
            if (screenWidth < 320f || screenHeight < 320f || rows < 1)
                throw new ArgumentOutOfRangeException(nameof(rows), "The respawn menu needs a display and at least one destination.");
            float content = rows * RowPitch;
            float height = Math.Min(screenHeight - 40f, HeaderHeight + content + FooterHeight);
            return new RespawnMenuLayout
            {
                Width = Math.Min(560f, screenWidth - 40f), Height = height,
                ListHeight = height - HeaderHeight - FooterHeight, ContentHeight = content
            };
        }
    }
}
