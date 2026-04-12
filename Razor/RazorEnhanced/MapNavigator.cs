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
    /// Supported triggers: Ctrl+Shift+LC, Ctrl+Alt+LC, F4+LC.
    /// Called every game tick from the main loop.
    /// </summary>
    internal static class MapNavigator
    {
        private static bool _leftWasDown;
        private static bool _fired;
        private static CancellationTokenSource _navCts;

        /// <summary>
        /// Called every game frame. Polls mouse/keyboard state to detect
        /// navigation triggers on the world map gump, then dispatches
        /// pathfinding to the clicked coordinates.
        /// </summary>
        public static void OnTick()
        {
            bool leftDown = Control.MouseButtons.HasFlag(MouseButtons.Left);

            if (World.Player == null)
            {
                _leftWasDown = leftDown;
                return;
            }

            bool leftDownEdge = leftDown && !_leftWasDown;

            // Reset fired flag when left mouse button is released
            if (!leftDown)
                _fired = false;

            if (leftDownEdge && !_fired && IsNavigateTrigger())
            {
                _fired = true;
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
            var mods = Control.ModifierKeys;

            // Ctrl+Shift+Left Click
            if (mods.HasFlag(Keys.Control) && mods.HasFlag(Keys.Shift))
                return true;

            // Ctrl+Alt+Left Click
            if (mods.HasFlag(Keys.Control) && mods.HasFlag(Keys.Alt))
                return true;

            // F4 held + Left Click — check via GetAsyncKeyState since F4 is not a modifier
            if (IsKeyDown(Keys.F4))
                return true;

            return false;
        }

        /// <summary>
        /// Check if a non-modifier key is currently pressed via Win32 GetAsyncKeyState.
        /// </summary>
        private static bool IsKeyDown(Keys key)
        {
            return (GetAsyncKeyState((int)key) & 0x8000) != 0;
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        private static void DispatchNavigation()
        {
            var coords = CUO.GetWorldMapCoordsUnderCursor();
            if (coords == null)
                return;

            var (destX, destY) = coords.Value;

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
