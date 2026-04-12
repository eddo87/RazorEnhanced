# Click-to-Navigate on WorldMap Design Spec

**Date:** 2026-04-12
**Status:** Draft
**Scope:** Ctrl+Double Left Click on ClassicUO WorldMapGump to pathfind player to that location

## Context

RazorEnhanced users want to click a location on the WorldMapGump and have their character automatically pathfind there — the same interaction model used by other UO assistants. The pathfinding backend (`PathFinding.Go()`) is solid after the recent stability work. What's missing is a way to capture a clicked map location and feed it to the pathfinder.

### Constraints discovered during research

1. **ClassicUO's plugin API does not forward left-click or right-click events to plugins.** In `GameController.cs`, left and right mouse buttons are explicitly filtered:
   ```csharp
   if (buttonType != MouseButtonType.Left && buttonType != MouseButtonType.Right)
   {
       Plugin.ProcessMouse(sdlEvent->button.button, 0);
   }
   ```
   Only middle-click, X-buttons, and wheel events reach `OnMouse(int button, int wheel)`.

2. **WorldMapGump computes world coordinates on-the-fly** — it does not store them as persistent fields. The gump has:
   - `_lastMousePosition` (Point?) — pixel position of cursor on the gump canvas
   - `_center` (Point) — world coordinate of map center
   - `Zoom` (float) — current zoom level
   - `_flipMap` (bool) — rotation state
   - `Width`, `Height` (int) — gump dimensions (inherited from base Gump)
   - `CanvasToWorld(int a_x, int a_y, out int out_x, out int out_y)` — private method that does the translation

3. **The Tick callback** fires every game frame and is where we'll detect the input, since mouse button state is available via `Control.MouseButtons` and modifier keys via `Control.ModifierKeys` at any time.

## 1. Trigger Detection

**File:** `Razor/Client/ClassicUO.cs` (Tick method) + new `MapNavigator` class

### 1.1 Input: Ctrl + Double Left Click

Detect via polling in the Tick callback:
- Check `Control.ModifierKeys.HasFlag(Keys.Control)` — Ctrl held
- Check `Control.MouseButtons.HasFlag(MouseButtons.Left)` — left mouse down

Double-click detection logic:
- Track the timestamp of the last Ctrl+Left click (when left button transitions from up to down while Ctrl is held)
- If a second Ctrl+Left click occurs within the system double-click interval (`SystemInformation.DoubleClickTime`, typically ~500ms), fire the navigate action
- After firing, set a `_fired` flag that resets when left mouse is released — prevents re-triggering while button is held

State machine:
```
IDLE → (Ctrl+Left down) → FIRST_CLICK → (Ctrl+Left up) → WAITING
WAITING → (Ctrl+Left down within DoubleClickTime) → FIRE → (Left up) → IDLE
WAITING → (timeout elapsed) → IDLE
```

### 1.2 Guard conditions

Before extracting coordinates, verify:
- `World.Player != null` — player is logged in
- WorldMapGump is open (GumpType == 18 found in UIManager.Gumps)
- `_lastMousePosition` is not null (cursor is actually over the gump canvas)

## 2. Coordinate Extraction

**File:** `Razor/RazorEnhanced/CUO.cs` (new method)

### 2.1 New method: `CUO.GetWorldMapCoordsUnderCursor()`

Returns `(int x, int y)?` — nullable tuple. Returns null if the WorldMapGump is not open or the cursor is not over it.

Implementation:
1. Enumerate `UIManager.Gumps` via reflection (same pattern as existing `GoToMarker`, `FreeView`, etc.)
2. Find gump with GumpType == 18
3. Read via reflection from the WorldMapGump instance:
   - `_lastMousePosition` — private field, `BindingFlags.Instance | BindingFlags.NonPublic`
   - `_center` — private field
   - `Zoom` — need to determine visibility (likely property or field)
   - `_flipMap` — private field
   - `Width`, `Height` — public properties on base Gump class
4. If `_lastMousePosition` is null, return null
5. Replicate `CanvasToWorld` math:
   ```csharp
   float zoom = /* reflected Zoom value */;
   int mouseX = lastMousePos.Value.X;
   int mouseY = lastMousePos.Value.Y;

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

   int worldX = center.X - (int)(newWidth / 2) + (int)newX;
   int worldY = center.Y - (int)(newHeight / 2) + (int)newY;
   ```

### 2.2 FNA Point type

ClassicUO uses `Microsoft.Xna.Framework.Point` (from the FNA assembly), not `System.Drawing.Point`. The reflected `_lastMousePosition` and `_center` fields return FNA Point values. Access their `.X` and `.Y` properties via reflection or dynamic dispatch. The existing `CUO.SetGumpOpenLocation()` already resolves the FNA assembly — follow that pattern.

### 2.3 Zoom field discovery

`Zoom` may be a public property or private field on WorldMapGump — determine at implementation time by reflecting over the type's members. Fall back to `BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic` search.

### 2.4 Reflection field caching

The existing CUO.cs methods re-resolve reflection metadata on every call. For the coordinate extraction method — which only fires on double-click, not every frame — this is acceptable. No need to cache FieldInfo/PropertyInfo.

## 3. Pathfinding Execution

**File:** new `MapNavigator` class (or static methods, TBD based on code organization)

### 3.1 Cancel-and-replace semantics

A static `CancellationTokenSource` field tracks the current navigation:
```csharp
private static CancellationTokenSource _navCts;
```

On each trigger:
1. Cancel any in-flight navigation: `_navCts?.Cancel()`
2. Create a new `CancellationTokenSource`
3. Capture the world coordinates from `CUO.GetWorldMapCoordsUnderCursor()`
4. Start pathfinding on a background thread:
   ```csharp
   var coords = CUO.GetWorldMapCoordsUnderCursor();
   if (coords == null) return;

   _navCts?.Cancel();
   _navCts = new CancellationTokenSource();

   Task.Run(() =>
   {
       var route = new PathFinding.Route
       {
           X = coords.Value.x,
           Y = coords.Value.y,
           Run = true,
           UseResync = true,
           Timeout = 120,
           MaxRetry = 3
       };
       PathFinding.Go(route);
   });
   ```

### 3.2 Route configuration

- `Run = true` — running is faster for cross-map travel
- `UseResync = true` — re-sync if path gets blocked
- `Timeout = 120` — 2 minutes is reasonable for long-distance travel
- `MaxRetry = 3` — retry on temporary obstacles

### 3.3 Threading

`PathFinding.Go()` is synchronous/blocking, so it must run on a background thread. `Task.Run()` is appropriate here. The cancellation token integration with Go() already exists from the pathfinding stability work.

## 4. Integration Points

### 4.1 Tick handler modification

**File:** `Razor/Client/ClassicUO.cs`, method `Tick()` (line 242)

Add a single call:
```csharp
private void Tick()
{
    Timer.Slice();
    MapNavigator.OnTick();  // <-- new

    while (CUOActionQueue.Count > 0)
    {
        Action action = CUOActionQueue.Dequeue();
        action?.Invoke();
    }
}
```

### 4.2 MapNavigator class location

**File:** `Razor/RazorEnhanced/MapNavigator.cs` (new file)

Static class containing:
- `OnTick()` — double-click state machine + trigger logic
- `_lastClickTime` — DateTime of first click
- `_leftWasDown` — bool for edge detection (up→down transition)
- `_fired` — bool debounce flag
- `_navCts` — CancellationTokenSource for cancel-and-replace

### 4.3 CUO.cs addition

**File:** `Razor/RazorEnhanced/CUO.cs`

New public static method `GetWorldMapCoordsUnderCursor()` following the same reflection pattern as existing methods.

## 5. Files Modified

| File | Change |
|------|--------|
| `Razor/RazorEnhanced/CUO.cs` | Add `GetWorldMapCoordsUnderCursor()` method |
| `Razor/RazorEnhanced/MapNavigator.cs` | New file — tick-based double-click detection + pathfinding dispatch |
| `Razor/Client/ClassicUO.cs` | Add `MapNavigator.OnTick()` call in `Tick()` method |

## 6. Out of Scope / Future

- **Path marker on WorldMapGump** — drawing a destination marker on the map at the target location (how the other assistant does it). Requires deeper reflection into gump rendering. Deferred.
- **Configurable hotkey** — currently hardcoded to Ctrl+Double Left Click. Could be made configurable via the HotKey UI later.
- **Visual feedback** — system messages for "navigating to..." / "arrived" / "path not found". Deferred.
- **Walk mode toggle** — always runs. Could add a Shift variant for walking later.
