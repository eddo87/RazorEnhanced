# Click-to-Navigate on WorldMap Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Ctrl+Double Left Click on ClassicUO's WorldMapGump reads the world coordinates under the cursor via reflection and pathfinds the player there.

**Architecture:** A new `MapNavigator` static class polls mouse/keyboard state each game tick via a state machine to detect Ctrl+Double Left Click. When triggered, it reads WorldMapGump's internal `_lastMousePosition`, `_center`, `Zoom`, and `_flipMap` fields via reflection (new method in `CUO.cs`), replicates the `CanvasToWorld` math to get world coordinates, then dispatches `PathFinding.Go()` on a background thread with cancel-and-replace semantics.

**Tech Stack:** C# / .NET Framework 4.7.2, WinForms (`Control.ModifierKeys`, `Control.MouseButtons`, `SystemInformation.DoubleClickTime`), System.Reflection, System.Threading.Tasks

**Spec:** `docs/superpowers/specs/2026-04-12-click-to-navigate-worldmap-design.md`

---

## File Map

| File | Action | Responsibility |
|------|--------|----------------|
| `Razor/RazorEnhanced/CUO.cs` | Modify (add method at end, before closing braces) | `GetWorldMapCoordsUnderCursor()` — reflection into WorldMapGump to extract world coords |
| `Razor/RazorEnhanced/MapNavigator.cs` | Create | Tick-based double-click state machine + pathfinding dispatch with cancel-and-replace |
| `Razor/Client/ClassicUO.cs` | Modify (line 244, inside `Tick()`) | Add `MapNavigator.OnTick()` call |
| `Razor/Razor.csproj` | Modify (add Compile Include) | Register new `MapNavigator.cs` in project |

---

### Task 1: Add `GetWorldMapCoordsUnderCursor()` to CUO.cs

**Files:**
- Modify: `Razor/RazorEnhanced/CUO.cs:973` (insert before closing `}`)

This method follows the exact same reflection pattern as the existing `GoToMarker()`, `FreeView()`, etc. in CUO.cs. It enumerates `UIManager.Gumps`, finds WorldMapGump (GumpType == 18), reads internal fields, and computes world coordinates.

- [ ] **Step 1: Add the `GetWorldMapCoordsUnderCursor()` method**

Insert before the closing `}` of the `CUO` class (line 974 of `CUO.cs`), after the `Following()` method:

```csharp
        /// <summary>
        /// Reads the world coordinates under the mouse cursor on the WorldMapGump.
        /// Returns null if the map is not open or the cursor is not over it.
        /// </summary>
        public static (int x, int y)? GetWorldMapCoordsUnderCursor()
        {
            if (Client.IsOSI)
                return null;

            var getAllGumps = ClassicUOClient.CUOAssembly?.GetType("ClassicUO.Game.Managers.UIManager")?.GetProperty("Gumps", BindingFlags.Public | BindingFlags.Static);
            if (getAllGumps == null)
                return null;

            var listOfGumps = getAllGumps.GetValue(null);
            if (listOfGumps == null)
                return null;

            IEnumerable<Object> temp = listOfGumps as IEnumerable<Object>;
            foreach (var gump in temp)
            {
                if (gump == null)
                    continue;

                var GumpType = ClassicUOClient.CUOAssembly?.GetType("ClassicUO.Game.UI.Gumps.Gump")?.GetProperty("GumpType", BindingFlags.Public | BindingFlags.Instance);
                if (GumpType == null)
                    continue;

                int GumpTypeEnum = (int)GumpType.GetValue(gump);
                if (GumpTypeEnum != 18) // 18 = WorldMapGump
                    continue;

                var WorldMapGumpType = ClassicUOClient.CUOAssembly?.GetType("ClassicUO.Game.UI.Gumps.WorldMapGump");
                if (WorldMapGumpType == null)
                    return null;

                // Read _lastMousePosition (Point? — nullable FNA Point)
                var lastMousePosField = WorldMapGumpType.GetField("_lastMousePosition", BindingFlags.Instance | BindingFlags.NonPublic);
                if (lastMousePosField == null)
                    return null;

                var lastMousePosValue = lastMousePosField.GetValue(gump);
                if (lastMousePosValue == null) // cursor not over the gump
                    return null;

                // _lastMousePosition is Nullable<Point> — unwrap to get the Point
                // Use dynamic to access .X and .Y on the FNA Point without referencing the type directly
                dynamic mousePos = lastMousePosValue;
                int mouseX = (int)mousePos.X;
                int mouseY = (int)mousePos.Y;

                // Read _center (Point — FNA Point, map center in world coords)
                var centerField = WorldMapGumpType.GetField("_center", BindingFlags.Instance | BindingFlags.NonPublic);
                if (centerField == null)
                    return null;
                dynamic center = centerField.GetValue(gump);
                int centerX = (int)center.X;
                int centerY = (int)center.Y;

                // Read Zoom (float — could be field or property)
                float zoom = 1f;
                var zoomProp = WorldMapGumpType.GetProperty("Zoom", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (zoomProp != null)
                {
                    zoom = Convert.ToSingle(zoomProp.GetValue(gump));
                }
                else
                {
                    var zoomField = WorldMapGumpType.GetField("Zoom", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    if (zoomField != null)
                        zoom = Convert.ToSingle(zoomField.GetValue(gump));
                }
                if (zoom <= 0f) zoom = 1f; // safety

                // Read _flipMap (bool)
                bool flipMap = false;
                var flipMapField = WorldMapGumpType.GetField("_flipMap", BindingFlags.Instance | BindingFlags.NonPublic);
                if (flipMapField != null)
                    flipMap = (bool)flipMapField.GetValue(gump);

                // Read Width and Height from base Gump class
                var baseGumpType = ClassicUOClient.CUOAssembly?.GetType("ClassicUO.Game.UI.Gumps.Gump");
                int gumpWidth = 0, gumpHeight = 0;
                var widthProp = baseGumpType?.GetProperty("Width", BindingFlags.Instance | BindingFlags.Public);
                var heightProp = baseGumpType?.GetProperty("Height", BindingFlags.Instance | BindingFlags.Public);
                if (widthProp != null) gumpWidth = (int)widthProp.GetValue(gump);
                if (heightProp != null) gumpHeight = (int)heightProp.GetValue(gump);

                if (gumpWidth == 0 || gumpHeight == 0)
                    return null;

                // Replicate CanvasToWorld math from WorldMapGump
                float newWidth = gumpWidth / zoom;
                float newHeight = gumpHeight / zoom;
                float newX = mouseX / zoom;
                float newY = mouseY / zoom;

                if (flipMap)
                {
                    float nw = (newWidth + newHeight) / 1.41f;
                    float nh = (newHeight - newWidth) / 1.41f;
                    newWidth = nw;
                    newHeight = nh;
                    float nx = (newX + newY) / 1.41f;
                    float ny = (newY - newX) / 1.41f;
                    newX = nx;
                    newY = ny;
                }

                int worldX = centerX - (int)(newWidth / 2) + (int)newX;
                int worldY = centerY - (int)(newHeight / 2) + (int)newY;

                return (worldX, worldY);
            }

            return null; // WorldMapGump not found
        }
```

- [ ] **Step 2: Verify it compiles**

Run: build in Visual Studio (Debug x86) or:
```bash
cd /c/Users/EdoardoCiccarelli/Documents/GitHub/RazorEnhanced
msbuild RazorEnhanced.sln /p:Configuration=Debug /p:Platform=x86 /t:Build /verbosity:minimal
```
Expected: build succeeds (warnings OK, no errors in CUO.cs)

- [ ] **Step 3: Commit**

```bash
git add Razor/RazorEnhanced/CUO.cs
git commit -m "feat: add GetWorldMapCoordsUnderCursor() to CUO class

Reads _lastMousePosition, _center, Zoom, and _flipMap from the
WorldMapGump via reflection and replicates CanvasToWorld math to
convert cursor pixel position to UO world coordinates."
```

---

### Task 2: Create MapNavigator.cs — double-click detection + pathfinding dispatch

**Files:**
- Create: `Razor/RazorEnhanced/MapNavigator.cs`

This is the core orchestration class. It runs a state machine on every tick to detect Ctrl+Double Left Click, then calls `CUO.GetWorldMapCoordsUnderCursor()` and dispatches `PathFinding.Go()` on a background thread.

- [ ] **Step 1: Create MapNavigator.cs**

Create the file at `Razor/RazorEnhanced/MapNavigator.cs`:

```csharp
using Assistant;
using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace RazorEnhanced
{
    /// <summary>
    /// Detects Ctrl+Double Left Click on the WorldMapGump and pathfinds
    /// the player to the clicked world coordinates.
    /// </summary>
    internal static class MapNavigator
    {
        // Double-click state machine
        private enum State { Idle, WaitingForSecondClick }

        private static State _state = State.Idle;
        private static DateTime _firstClickTime;
        private static bool _leftWasDown;
        private static bool _fired;

        // Cancel-and-replace: tracks in-flight pathfinding
        private static CancellationTokenSource _navCts;

        /// <summary>
        /// Called every game tick from ClassicUO.Tick().
        /// Polls mouse + keyboard state to detect Ctrl+Double Left Click.
        /// </summary>
        internal static void OnTick()
        {
            if (World.Player == null)
                return;

            bool leftDown = Control.MouseButtons.HasFlag(MouseButtons.Left);
            bool ctrlHeld = Control.ModifierKeys.HasFlag(Keys.Control);

            // Reset fired flag when left mouse is released
            if (!leftDown)
                _fired = false;

            // Detect left-button down edge (was up, now down) with Ctrl held
            bool leftPressed = leftDown && !_leftWasDown && ctrlHeld;
            _leftWasDown = leftDown;

            if (_fired)
                return;

            switch (_state)
            {
                case State.Idle:
                    if (leftPressed)
                    {
                        _firstClickTime = DateTime.Now;
                        _state = State.WaitingForSecondClick;
                    }
                    break;

                case State.WaitingForSecondClick:
                    if (leftPressed)
                    {
                        double elapsed = (DateTime.Now - _firstClickTime).TotalMilliseconds;
                        if (elapsed <= SystemInformation.DoubleClickTime)
                        {
                            // Double-click detected — fire navigation
                            _fired = true;
                            _state = State.Idle;
                            NavigateToClickedLocation();
                        }
                        else
                        {
                            // Too slow — treat as a new first click
                            _firstClickTime = DateTime.Now;
                        }
                    }
                    else
                    {
                        // Check if we've exceeded the double-click window
                        double elapsed = (DateTime.Now - _firstClickTime).TotalMilliseconds;
                        if (elapsed > SystemInformation.DoubleClickTime)
                        {
                            _state = State.Idle;
                        }
                    }
                    break;
            }
        }

        private static void NavigateToClickedLocation()
        {
            var coords = CUO.GetWorldMapCoordsUnderCursor();
            if (coords == null)
                return;

            int destX = coords.Value.x;
            int destY = coords.Value.y;

            // Cancel any in-flight pathfinding
            _navCts?.Cancel();
            _navCts = new CancellationTokenSource();

            Task.Run(() =>
            {
                var route = new PathFinding.Route
                {
                    X = destX,
                    Y = destY,
                    Run = true,
                    UseResync = true,
                    Timeout = 120,
                    MaxRetry = 3
                };
                PathFinding.Go(route);
            });
        }
    }
}
```

- [ ] **Step 2: Add MapNavigator.cs to Razor.csproj**

Open `Razor/Razor.csproj` and add a `<Compile Include>` entry for the new file. Insert it after line 516 (`<Compile Include="RazorEnhanced\Macros\MacroManager.cs" />`) and before line 517 (`<Compile Include="RazorEnhanced\PacketLogger.cs" />`):

```xml
    <Compile Include="RazorEnhanced\MapNavigator.cs" />
```

- [ ] **Step 3: Verify it compiles**

Run: build in Visual Studio (Debug x86) or:
```bash
cd /c/Users/EdoardoCiccarelli/Documents/GitHub/RazorEnhanced
msbuild RazorEnhanced.sln /p:Configuration=Debug /p:Platform=x86 /t:Build /verbosity:minimal
```
Expected: build succeeds

- [ ] **Step 4: Commit**

```bash
git add Razor/RazorEnhanced/MapNavigator.cs Razor/Razor.csproj
git commit -m "feat: add MapNavigator for click-to-navigate on WorldMap

Static class with tick-based state machine that detects Ctrl+Double
Left Click, reads world coords from WorldMapGump via CUO reflection,
and dispatches PathFinding.Go() on a background thread with
cancel-and-replace semantics."
```

---

### Task 3: Wire MapNavigator.OnTick() into the game tick

**Files:**
- Modify: `Razor/Client/ClassicUO.cs:242-251` (inside `Tick()` method)

This is a one-line addition that calls MapNavigator on every frame.

- [ ] **Step 1: Add the OnTick call to Tick()**

In `Razor/Client/ClassicUO.cs`, find the `Tick()` method (line 242):

```csharp
        private void Tick()
        {
            Timer.Slice();

            while (CUOActionQueue.Count > 0)
```

Change to:

```csharp
        private void Tick()
        {
            Timer.Slice();
            RazorEnhanced.MapNavigator.OnTick();

            while (CUOActionQueue.Count > 0)
```

- [ ] **Step 2: Verify it compiles**

Run: build in Visual Studio (Debug x86) or:
```bash
cd /c/Users/EdoardoCiccarelli/Documents/GitHub/RazorEnhanced
msbuild RazorEnhanced.sln /p:Configuration=Debug /p:Platform=x86 /t:Build /verbosity:minimal
```
Expected: build succeeds

- [ ] **Step 3: Commit**

```bash
git add Razor/Client/ClassicUO.cs
git commit -m "feat: wire MapNavigator.OnTick() into ClassicUO tick loop

Calls the click-to-navigate detection on every game frame so
Ctrl+Double Left Click on the WorldMapGump triggers pathfinding."
```

---

### Task 4: Manual integration test

**Files:** none (runtime testing)

This feature cannot be unit tested — it requires a running ClassicUO client with a WorldMapGump open. Test manually.

- [ ] **Step 1: Launch the game**

Start ClassicUO via RazorEnhanced, log into a character on a private shard.

- [ ] **Step 2: Open the WorldMapGump**

Open the world map in ClassicUO (default key or via paperdoll menu).

- [ ] **Step 3: Test basic navigation**

Hover the cursor over a nearby location on the map (within ~50 tiles of the player). Ctrl+Double Left Click. Verify the player character starts running toward that location.

- [ ] **Step 4: Test cancel-and-replace**

While the player is pathfinding to a location, Ctrl+Double Left Click on a different location. Verify the player redirects to the new destination.

- [ ] **Step 5: Test guard conditions**

1. Close the WorldMapGump. Ctrl+Double Left Click anywhere. Verify nothing happens.
2. Open the map. Move the mouse off the map gump. Ctrl+Double Left Click. Verify nothing happens.
3. Single Ctrl+Left Click (not double). Verify nothing happens.
4. Double Left Click without Ctrl. Verify nothing happens (normal map behavior).

- [ ] **Step 6: Test with flip-map mode**

If the WorldMapGump has a rotation/flip toggle, enable it. Ctrl+Double Left Click on a location. Verify the player navigates to the correct world coordinates (not rotated incorrectly).

- [ ] **Step 7: Test long-distance navigation**

Ctrl+Double Left Click on a location far across the map. Verify the player starts running and eventually arrives (or times out after ~2 minutes with no freeze/crash).
