using Assistant;
using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace RazorEnhanced
{
    /// <summary>
    /// Detects Ctrl+Double Left Click on the WorldMapGump and dispatches
    /// PathFinding.Go() on a background thread with cancel-and-replace semantics.
    /// Called every game tick from the main loop.
    /// </summary>
    internal static class MapNavigator
    {
        private enum State
        {
            Idle,
            WaitingForSecondClick
        }

        private static State _state = State.Idle;
        private static DateTime _firstClickTime;
        private static bool _leftWasDown;
        private static bool _fired;
        private static CancellationTokenSource _navCts;

        /// <summary>
        /// Called every game frame. Polls mouse/keyboard state to detect
        /// Ctrl+Double Left Click on the world map gump, then dispatches
        /// pathfinding navigation to the clicked coordinates.
        /// </summary>
        public static void OnTick()
        {
            bool leftDown = Control.MouseButtons.HasFlag(MouseButtons.Left);

            if (World.Player == null)
            {
                _leftWasDown = leftDown;
                return;
            }

            bool ctrlHeld = Control.ModifierKeys.HasFlag(Keys.Control);
            bool leftDownEdge = leftDown && !_leftWasDown;

            // Reset fired flag when left mouse button is released
            if (!leftDown)
                _fired = false;

            switch (_state)
            {
                case State.Idle:
                    if (ctrlHeld && leftDownEdge)
                    {
                        _firstClickTime = DateTime.UtcNow;
                        _state = State.WaitingForSecondClick;
                    }
                    break;

                case State.WaitingForSecondClick:
                    // Check for timeout
                    if ((DateTime.UtcNow - _firstClickTime).TotalMilliseconds > SystemInformation.DoubleClickTime)
                    {
                        _state = State.Idle;
                        break;
                    }

                    if (ctrlHeld && leftDownEdge && !_fired)
                    {
                        _fired = true;
                        _state = State.Idle;
                        DispatchNavigation();
                    }
                    break;
            }

            _leftWasDown = leftDown;
        }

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
                    // Expected when navigation is cancelled by a new double-click
                }
            }, cts.Token);
        }
    }
}
