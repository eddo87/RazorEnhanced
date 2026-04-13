using Assistant;
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace RazorEnhanced
{
    /// <summary>
    /// Polls %TEMP%/cuo_nav_request.txt each tick.  When ClassicUO writes
    /// coordinates there (on Ctrl+Click on the WorldMap), we consume them
    /// and dispatch PathFinding.Go() on a background thread.
    /// CUO handles the map marker drawing entirely in memory.
    /// </summary>
    internal static class MapNavigator
    {
        private static CancellationTokenSource _navCts;
        private static bool _navigating;
        private static readonly string NavFile = Path.Combine(
            Path.GetTempPath(), "cuo_nav_request.txt");

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        private const int VK_UP = 0x26;
        private const int VK_DOWN = 0x28;
        private const int VK_LEFT = 0x25;
        private const int VK_RIGHT = 0x27;
        private const int VK_ESCAPE = 0x1B;
        private const int VK_RBUTTON = 0x02;

        private static bool IsKeyDown(int vk)
        {
            return (GetAsyncKeyState(vk) & 0x8000) != 0;
        }

        public static void OnTick()
        {
            if (World.Player == null)
                return;

            // Cancel navigation if player takes manual control
            if (_navigating && (IsKeyDown(VK_UP) || IsKeyDown(VK_DOWN) ||
                IsKeyDown(VK_LEFT) || IsKeyDown(VK_RIGHT) ||
                IsKeyDown(VK_RBUTTON) || IsKeyDown(VK_ESCAPE)))
            {
                CancelNavigation();
            }

            // Read nav request from CUO
            try
            {
                if (File.Exists(NavFile))
                {
                    string content = File.ReadAllText(NavFile).Trim();
                    File.Delete(NavFile);

                    var parts = content.Split(',');
                    if (parts.Length >= 2 &&
                        int.TryParse(parts[0], out int destX) &&
                        int.TryParse(parts[1], out int destY))
                    {
                        Navigate(destX, destY);
                    }
                }
            }
            catch { }
        }

        public static void CancelNavigation()
        {
            if (!_navigating) return;
            _navigating = false;

            var old = _navCts;
            _navCts = null;
            old?.Cancel();

            // Signal CUO to clear the map marker
            try
            {
                string clearFile = Path.Combine(Path.GetTempPath(), "cuo_nav_clear.txt");
                File.WriteAllText(clearFile, "cancel");
            }
            catch { }

            Misc.SendMessage("[MapNav] Navigation cancelled", 33);
        }

        private static void Navigate(int destX, int destY)
        {
            // Cancel any in-flight navigation
            _navigating = false;
            var old = _navCts;
            _navCts = null;
            old?.Cancel();  // Don't Dispose -- let GC handle it

            Misc.SendMessage($"[MapNav] Walking to ({destX}, {destY})", 68);

            var cts = new CancellationTokenSource();
            _navCts = cts;
            _navigating = true;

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
                    bool ok = PathFinding.Go(route);
                    // Only clear _navigating if we're still the current task
                    if (_navCts == cts)
                    {
                        _navigating = false;
                        // Signal CUO to clear the map marker
                        try
                        {
                            string clearFile = Path.Combine(Path.GetTempPath(), "cuo_nav_clear.txt");
                            File.WriteAllText(clearFile, "done");
                        }
                        catch { }

                        if (ok)
                            Misc.SendMessage($"[MapNav] Arrived at ({destX}, {destY})", 68);
                        else if (!cts.Token.IsCancellationRequested)
                            Misc.SendMessage($"[MapNav] Could not reach ({destX}, {destY})", 38);
                    }
                }
                catch (OperationCanceledException) { /* replaced by newer nav -- don't touch _navigating */ }
                catch (Exception ex)
                {
                    if (_navCts == cts)
                    {
                        _navigating = false;
                        Misc.SendMessage($"[MapNav] Error: {ex.Message}", 38);
                    }
                }
            }, cts.Token);
        }
    }
}
