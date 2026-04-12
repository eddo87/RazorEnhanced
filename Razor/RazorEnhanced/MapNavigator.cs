using Assistant;
using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace RazorEnhanced
{
    /// <summary>
    /// Detects click-to-navigate triggers on the WorldMapGump and dispatches
    /// PathFinding.Go() on a background thread with cancel-and-replace semantics.
    /// Called every game tick from the main loop.
    /// Uses Win32 GetAsyncKeyState for all input detection since WinForms APIs
    /// may not see input when ClassicUO's SDL window has focus.
    /// </summary>
    internal static class MapNavigator
    {
        private static bool _leftWasDown;
        private static bool _fired;
        private static CancellationTokenSource _navCts;
        private static int _debugThrottle;

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        // Virtual key codes
        private const int VK_LBUTTON = 0x01;
        private const int VK_SHIFT = 0x10;
        private const int VK_CONTROL = 0x11;
        private const int VK_MENU = 0x12;  // Alt
        private const int VK_F4 = 0x73;

        private static bool IsKeyDown(int vk)
        {
            return (GetAsyncKeyState(vk) & 0x8000) != 0;
        }

        /// <summary>
        /// Called every game frame from ClassicUO tick loop.
        /// </summary>
        public static void OnTick()
        {
            bool leftDown = IsKeyDown(VK_LBUTTON);

            if (World.Player == null)
            {
                _leftWasDown = leftDown;
                return;
            }

            bool leftDownEdge = leftDown && !_leftWasDown;

            // Debug: periodically log state so we can verify OnTick runs
            // and input detection works. Remove once confirmed working.
            _debugThrottle++;
            if (_debugThrottle >= 60) // roughly once per second at 60fps
            {
                _debugThrottle = 0;
                bool shift = IsKeyDown(VK_SHIFT);
                bool ctrl = IsKeyDown(VK_CONTROL);
                bool alt = IsKeyDown(VK_MENU);
                if (shift || ctrl || alt || leftDown)
                {
                    Misc.SendMessage($"[MapNav] L={leftDown} Shift={shift} Ctrl={ctrl} Alt={alt}", 68);
                }
            }

            // Reset fired flag when left mouse button is released
            if (!leftDown)
                _fired = false;

            if (leftDownEdge && !_fired && IsNavigateTrigger())
            {
                _fired = true;
                Misc.SendMessage("[MapNav] Trigger detected! Attempting navigation...", 68);
                DispatchNavigation();
            }

            _leftWasDown = leftDown;
        }

        /// <summary>
        /// Returns true if a navigate-to-map trigger key combo is currently held.
        /// Supports: Ctrl+Shift+LC, Ctrl+Alt+LC, F4+LC.
        /// </summary>
        private static bool IsNavigateTrigger()
        {
            bool ctrl = IsKeyDown(VK_CONTROL);
            bool shift = IsKeyDown(VK_SHIFT);
            bool alt = IsKeyDown(VK_MENU);
            bool f4 = IsKeyDown(VK_F4);

            // Ctrl+Shift+Left Click
            if (ctrl && shift)
                return true;

            // Ctrl+Alt+Left Click
            if (ctrl && alt)
                return true;

            // F4+Left Click
            if (f4)
                return true;

            return false;
        }

        private static void DispatchNavigation()
        {
            var coords = CUO.GetWorldMapCoordsUnderCursor();
            if (coords == null)
            {
                Misc.SendMessage("[MapNav] No coords — map not open or cursor not on it", 38);
                return;
            }

            var (destX, destY) = coords.Value;
            Misc.SendMessage($"[MapNav] Navigating to ({destX}, {destY})", 68);

            // Cancel and dispose any in-flight pathfinding
            var old = _navCts;
            old?.Cancel();
            old?.Dispose();

            var cts = new CancellationTokenSource();
            _navCts = cts;

            Task.Run(() =>
            {
                try
                {
                    var route = new PathFinding.Route
                    {
                        X = destX,
                        Y = destY,
                        Run = true,
                        UseResync = true,
                        Timeout = 120,
                        MaxRetry = 3,
                        ExternalToken = cts.Token
                    };
                    PathFinding.Go(route);
                }
                catch (OperationCanceledException)
                {
                    // Expected when navigation is cancelled by a new click
                }
            }, cts.Token);
        }
    }
}
