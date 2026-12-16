using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using ScoreboardStudio.Core;

namespace ScoreboardStudio.App;

public partial class MainWindow
{
    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    private async Task CheckFieldZoom(string directory)
    {
        void Require(bool value, string message) { if (!value) throw new Exception(message); }
        var saved = fields.ToArray();
        var geometry = saved.Select(f => (f.Region, f.OutputRegion)).ToArray();
        bool wasDirty = dirty;
        var cursor = BoxCanvas.PointToScreen(Mouse.GetPosition(BoxCanvas));
        async Task Pointer(Point source)
        {
            var screen = BoxCanvas.PointToScreen(new(source.X * VideoSurface.Width, source.Y * VideoSurface.Height));
            Require(SetCursorPos((int)Math.Round(screen.X), (int)Math.Round(screen.Y)), "Could not position the test pointer.");
            await Task.Delay(40);
            Mouse.Synchronize();
        }
        MouseButtonEventArgs Button(MouseButton button, RoutedEvent routed) =>
            new(Mouse.PrimaryDevice, 0, button) { RoutedEvent = routed };
        void Unchanged()
        {
            Require(saved.Select(f => (f.Region, f.OutputRegion)).SequenceEqual(geometry), "Fields navigation changed saved geometry.");
            Require(dirty == wasDirty, "Fields navigation marked the setup dirty.");
        }
        try
        {
            Activate(); WorkspaceTabs.SelectedIndex = 0; UpdateLayout(); RefreshPreview();
            FieldList.SelectedItem = saved[0];
            ZoomSelectedFieldClick(this, new()); UpdateLayout();
            Require(FieldZoom.Value > 1 && ContainsPoint(fieldView, new(saved[0].Region.X + saved[0].Region.Width / 2,
                saved[0].Region.Y + saved[0].Region.Height / 2)), "Zoom to selected did not frame the crop.");
            Unchanged();
            ResetFieldZoom(); FieldZoom.Value = 4; UpdateLayout();
            var anchor = new Point(fieldView.X + fieldView.Width * .35, fieldView.Y + fieldView.Height * .4);
            await Pointer(anchor);
            var before = NormalPoint(new MouseEventArgs(Mouse.PrimaryDevice, 0));
            var wheel = new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, 120) { RoutedEvent = Mouse.PreviewMouseWheelEvent };
            BoxCanvas.RaiseEvent(wheel); UpdateLayout();
            var after = NormalPoint(new MouseEventArgs(Mouse.PrimaryDevice, 0));
            Require(wheel.Handled && FieldZoom.Value == 5 && (after - before).Length < .001, "Fields wheel zoom moved the point under the cursor.");
            foreach (double zoom in new[] { 1.0, 4, 32 })
            {
                FieldZoom.Value = zoom;
                foreach (bool right in new[] { false, true }) foreach (bool bottom in new[] { false, true })
                {
                    FieldHorizontalScroll.Value = right ? FieldHorizontalScroll.Maximum : 0;
                    FieldVerticalScroll.Value = bottom ? FieldVerticalScroll.Maximum : 0;
                    var source = FieldViewport.TranslatePoint(new(right ? FieldViewport.ActualWidth : 0, bottom ? FieldViewport.ActualHeight : 0), BoxCanvas);
                    Require((right ? source.X / VideoSurface.Width >= 1 - 1e-8 : source.X / VideoSurface.Width <= 1e-8) &&
                        (bottom ? source.Y / VideoSurface.Height >= 1 - 1e-8 : source.Y / VideoSurface.Height <= 1e-8), $"Source edge is unreachable through scrollbars: zoom={zoom}, right={right}, bottom={bottom}, source={source}, view={fieldView}, size={VideoSurface.Width}x{VideoSurface.Height}.");
                }
            }
            Unchanged();
            ResetFieldZoom(); FieldZoom.Value = 4; UpdateLayout(); await Pointer(new(.5, .5));
            var center = fieldCenter;
            BoxCanvas.RaiseEvent(Button(MouseButton.Middle, Mouse.PreviewMouseDownEvent));
            Require(fieldPanning && BoxCanvas.IsMouseCaptured && !dragging, "Middle mouse did not start navigation independently of editing.");
            PanFields(new(fieldPanStart.X + 25, fieldPanStart.Y + 15));
            Require(fieldCenter.X < center.X && fieldCenter.Y < center.Y && FieldZoom.Value == 4, "Panning changed zoom or moved in the wrong direction.");
            BoxCanvas.RaiseEvent(Button(MouseButton.Middle, Mouse.PreviewMouseUpEvent));
            Require(!fieldPanning && !BoxCanvas.IsMouseCaptured, "Panning did not release capture.");
            Unchanged();

            // Exercise the existing crop handlers against the transformed canvas.
            var field = saved[0]; fields.Clear(); fields.Add(field);
            field.Region = new(.4, .4, .12, .12); SyncFields(); FieldList.SelectedItem = field;
            ResetFieldZoom(); FieldZoom.Value = 4; UpdateLayout();
            var view = fieldView; var original = field.Region;
            await Pointer(new(.46, .46));
            CanvasDown(BoxCanvas, Button(MouseButton.Left, Mouse.MouseDownEvent));
            Require(dragging && cropHandle == BoxHandle.Move, $"Zoomed crop interior could not be grabbed: dragging={dragging}, handle={cropHandle}, point={NormalPoint(new MouseEventArgs(Mouse.PrimaryDevice, 0))}, region={field.Region}, viewport={FieldViewport.ActualWidth}x{FieldViewport.ActualHeight}, view={fieldView}, source={engine.Preview.Source is not null}.");
            await Pointer(new(.48, .47));
            CanvasMove(BoxCanvas, new MouseEventArgs(Mouse.PrimaryDevice, 0));
            CanvasUp(BoxCanvas, Button(MouseButton.Left, Mouse.MouseUpEvent));
            Require(Math.Abs(field.Region.X - .42) < .003 && Math.Abs(field.Region.Y - .41) < .003 &&
                field.Region.Width == original.Width && fieldView == view && FieldZoom.Value == 4 && field.OutputRegion == geometry[0].OutputRegion,
                "Moving a zoomed crop changed view, size, output placement, or used incorrect coordinates.");
            original = field.Region;
            await Pointer(new(original.X + original.Width, original.Y + original.Height));
            CanvasDown(BoxCanvas, Button(MouseButton.Left, Mouse.MouseDownEvent));
            Require(dragging && cropHandle == BoxHandle.BottomRight, "Zoomed bottom-right grip could not be grabbed.");
            await Pointer(new(original.X + original.Width + .02, original.Y + original.Height + .02));
            CanvasMove(BoxCanvas, new MouseEventArgs(Mouse.PrimaryDevice, 0));
            CanvasUp(BoxCanvas, Button(MouseButton.Left, Mouse.MouseUpEvent));
            Require(field.Region.X == original.X && field.Region.Y == original.Y && Math.Abs(field.Region.Width - original.Width - .02) < .003 &&
                fieldView == view, "Zoomed resize moved its opposite corner or changed zoom.");
            original = field.Region;
            await Pointer(new(original.X, original.Y + original.Height/2));
            CanvasDown(BoxCanvas, Button(MouseButton.Left, Mouse.MouseDownEvent));
            Require(dragging && cropHandle == BoxHandle.Left, "Zoomed left edge could not be grabbed.");
            await Pointer(new(original.X + .02, original.Y + original.Height/2 + .03));
            CanvasMove(BoxCanvas, new MouseEventArgs(Mouse.PrimaryDevice, 0));
            CanvasUp(BoxCanvas, Button(MouseButton.Left, Mouse.MouseUpEvent));
            Require(Math.Abs(field.Region.X - original.X - .02)<.003 && field.Region.Y==original.Y &&
                field.Region.Height==original.Height && Math.Abs(field.Region.X+field.Region.Width-original.X-original.Width)<1e-9 &&
                fieldView==view && field.OutputRegion==geometry[0].OutputRegion,"Zoomed edge drag changed another edge, view or output.");
            DrawClick(this, new()); await Pointer(new(.55, .55));
            CanvasDown(BoxCanvas, Button(MouseButton.Left, Mouse.MouseDownEvent));
            await Pointer(new(.59, .59)); CanvasMove(BoxCanvas, new MouseEventArgs(Mouse.PrimaryDevice, 0));
            CanvasUp(BoxCanvas, Button(MouseButton.Left, Mouse.MouseUpEvent));
            Require(fields.Count == 2 && Math.Abs(Selected!.Region.X - .55) < .003 && Math.Abs(Selected.Region.Width - .04) < .003 && fieldView == view,
                "Drawing at zoom did not use source coordinates.");
            fields.Clear(); foreach (var item in saved) fields.Add(item);
            for (int i = 0; i < saved.Length; i++) { saved[i].Region = geometry[i].Region; saved[i].OutputRegion = geometry[i].OutputRegion; }
            SyncFields(); FieldList.SelectedItem = saved[0]; PushPlan();
            ZoomSelectedFieldClick(this, new()); await Task.Delay(200); RefreshPreview(); UpdateLayout();
            Notice.Text = "Scroll to zoom; Space + drag or middle mouse to pan. Crop positions stay in source coordinates.";
            CaptureWindow(Path.Combine(directory, "fields-zoom.png"));
            var keptView = fieldView;
            WorkspaceTabs.SelectedIndex = 1; CompositionZoom.Value = 3;
            WorkspaceTabs.SelectedIndex = 0; UpdateLayout();
            Require(fieldView == keptView, "Outputs zoom or tab switching reset the Fields view.");
            ResetFieldZoom(); UpdateLayout(); CaptureWindow(Path.Combine(directory, "fields-fit.png"));
            File.WriteAllText(Path.Combine(directory, "fields-zoom-checks.txt"),
                "PASS: pointer-anchored routed wheel zoom; all source edges at 1x/4x/32x; middle-button pan/capture release; real pointer crop move, corner resize and drawing at 4x; unchanged output placement; independent view across tabs; navigation preserves geometry and dirty state.\n");
        }
        finally
        {
            dragging = false; drawing = false; draft = null; EndFieldPan(); BoxCanvas.ReleaseMouseCapture();
            fields.Clear(); foreach (var field in saved) fields.Add(field);
            for (int i = 0; i < saved.Length; i++) { saved[i].Region = geometry[i].Region; saved[i].OutputRegion = geometry[i].OutputRegion; }
            ResetFieldZoom(); SyncFields(); FieldList.SelectedItem = saved[0]; PushPlan(); dirty = wasDirty;
            SetCursorPos((int)cursor.X, (int)cursor.Y);
        }
    }
}
