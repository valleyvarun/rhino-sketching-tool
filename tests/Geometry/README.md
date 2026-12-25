Run these commands from the repository root to test the shared drawing code against Rhino 8 and Rhino 9 respectively. The first command uses the Rhino 8 reference assembly from the NuGet cache. Adjust `-RhinoCommonPath` for a custom location.

```powershell
powershell -ExecutionPolicy Bypass -File tests/Geometry/run.ps1
powershell -ExecutionPolicy Bypass -File tests/Geometry/run.ps1 -RhinoCommonPath 'C:\Program Files\Rhino 9\System\RhinoCommon.dll'
```

The tests compile the actual screen-space shape recognizer and run without launching Rhino or accessing any document.

The checks cover noisy straight lines, ellipses in both drawing directions, rectangle closure/corners, and rejection of freehand waves, tiny gestures and coincident points.

They also cover the grid that marks a picked drawing plane (`PlaneGridShape.cs`): that it is one closed polyline drawing every row and column, that the plane is read back from it after it has been moved, turned, scaled, stretched, mirrored or sheared, and that a grid squashed flat or with invalid points is refused.

Native Rhino acceptance checks (require the rebuilt plugin in a test document):

1. Capture view A, pick it in **Over view**, and draw. Orbit and verify that the sketch stays on its original plane in the model. Restore A and verify that it lines up with the original pen path.
2. Capture B from a different camera, draw on B, and frame both sketches in another viewport. Each should stay on its own plane. Select and erase each sketch at its projected position.
3. Capture C at the same camera as A. Check that A and C can be picked separately. Rename or delete C and verify its sketches keep their world positions.
4. Change viewport aspect ratio, pan, zoom, and change the lens. The sketch should project like other 3D geometry and retain its world coordinates.
5. Open an older 3dm with sketches drawn over a saved view. Check them from other angles and verify their original model geometry survives save and reopen.
6. Partially erase a colored view sketch from a different viewport. Undo/redo and save/reopen should preserve its geometry, color, brush data and source-view metadata.
