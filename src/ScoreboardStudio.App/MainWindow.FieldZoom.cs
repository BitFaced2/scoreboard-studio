using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using ScoreboardStudio.Core;

namespace ScoreboardStudio.App;

public partial class MainWindow
{
    // View state only. Source crops, perspective corners and output positions
    // remain in their original coordinates beneath this render transform.
    private Point fieldCenter = new(.5, .5);
    private bool fieldViewUpdating, fieldPanning;
    private Point fieldPanStart, fieldPanCenter;
    private double fieldPanUnits;
    private Crop fieldView = new(0, 0, 1, 1);

    private double FieldFitScale => Math.Max(.001, Math.Min(FieldViewport.ActualWidth / VideoSurface.Width,
        FieldViewport.ActualHeight / VideoSurface.Height));

    private void FieldViewportSizeChanged(object sender, SizeChangedEventArgs e) => UpdateFieldView();
    private void FieldViewportLoaded(object sender, RoutedEventArgs e) => UpdateFieldView();

    private void UpdateFieldView()
    {
        if (!ready || FieldViewport.ActualWidth <= 0 || FieldViewport.ActualHeight <= 0) return;
        double zoom = FieldZoom.Value, scale = FieldFitScale * zoom;
        double width = FieldViewport.ActualWidth / (VideoSurface.Width * scale);
        double height = FieldViewport.ActualHeight / (VideoSurface.Height * scale);
        fieldCenter = new(width >= 1 ? .5 : Math.Clamp(fieldCenter.X, width / 2, 1 - width / 2),
            height >= 1 ? .5 : Math.Clamp(fieldCenter.Y, height / 2, 1 - height / 2));
        fieldView = new(fieldCenter.X - width / 2, fieldCenter.Y - height / 2, width, height);
        VideoSurface.RenderTransform = new MatrixTransform(scale, 0, 0, scale,
            -fieldView.X * VideoSurface.Width * scale, -fieldView.Y * VideoSurface.Height * scale);
        // Apply the transform before measuring screen-sized grips and hit areas.
        VideoSurface.UpdateLayout();
        FieldZoomLabel.Text = $"{zoom:0.##}×";
        fieldViewUpdating = true;
        FieldHorizontalScroll.Maximum = Math.Max(0, 1 - width);
        FieldVerticalScroll.Maximum = Math.Max(0, 1 - height);
        FieldHorizontalScroll.ViewportSize = width;
        FieldVerticalScroll.ViewportSize = height;
        FieldHorizontalScroll.LargeChange = width * .8;
        FieldVerticalScroll.LargeChange = height * .8;
        FieldHorizontalScroll.Value = Math.Max(0, fieldView.X);
        FieldVerticalScroll.Value = Math.Max(0, fieldView.Y);
        fieldViewUpdating = false;
        RenderBoxes();
    }

    private void ResetFieldZoom()
    {
        EndFieldPan();
        fieldViewUpdating = true;
        FieldZoom.Value = 1;
        fieldCenter = new(.5, .5);
        fieldViewUpdating = false;
        UpdateFieldView();
    }

    private void FieldZoomChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!ready || fieldViewUpdating) return;
        UpdateFieldView();
    }

    private void FitFieldsClick(object sender, RoutedEventArgs e) => ResetFieldZoom();

    private void ZoomSelectedFieldClick(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } field || EditingPerspective) return;
        var crop = field.Region;
        fieldCenter = new(crop.X + crop.Width / 2, crop.Y + crop.Height / 2);
        fieldViewUpdating = true;
        double scale = Math.Min(FieldViewport.ActualWidth / (crop.Width * VideoSurface.Width * 1.6),
            FieldViewport.ActualHeight / (crop.Height * VideoSurface.Height * 1.6));
        FieldZoom.Value = Math.Clamp(scale / FieldFitScale, 1, 32);
        fieldViewUpdating = false;
        UpdateFieldView();
    }

    private void FieldWheel(object sender, MouseWheelEventArgs e)
    {
        e.Handled = true;
        if (dragging || fieldPanning) return;
        var point = e.GetPosition(FieldViewport);
        ZoomFieldsAt(new(point.X / Math.Max(1, FieldViewport.ActualWidth), point.Y / Math.Max(1, FieldViewport.ActualHeight)), e.Delta);
    }

    private void ZoomFieldsAt(Point fraction, int delta)
    {
        double fx = Math.Clamp(fraction.X, 0, 1), fy = Math.Clamp(fraction.Y, 0, 1);
        var at = new Point(fieldView.X + fx * fieldView.Width, fieldView.Y + fy * fieldView.Height);
        double previousZoom = FieldZoom.Value;
        fieldViewUpdating = true;
        FieldZoom.Value = Math.Clamp(FieldZoom.Value * Math.Pow(1.25, delta / 120.0), 1, 32);
        fieldViewUpdating = false;
        double ratio = previousZoom / FieldZoom.Value;
        fieldCenter = new(at.X + (.5 - fx) * fieldView.Width * ratio, at.Y + (.5 - fy) * fieldView.Height * ratio);
        UpdateFieldView();
    }

    private void FieldScrollChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!ready || fieldViewUpdating) return;
        fieldCenter = new(FieldHorizontalScroll.Value + fieldView.Width / 2, FieldVerticalScroll.Value + fieldView.Height / 2);
        UpdateFieldView();
    }

    private void FieldPanDown(object sender, MouseButtonEventArgs e)
    {
        if (dragging || !(e.ChangedButton == MouseButton.Middle ||
            e.ChangedButton == MouseButton.Left && Keyboard.IsKeyDown(Key.Space))) return;
        fieldPanning = true;
        fieldPanStart = e.GetPosition(SourcePreviewBorder);
        fieldPanCenter = fieldCenter;
        fieldPanUnits = CanvasUnits(1);
        BoxCanvas.Focus();
        BoxCanvas.CaptureMouse();
        BoxCanvas.Cursor = Cursors.Hand;
        e.Handled = true;
    }

    private void FieldPanMove(object sender, MouseEventArgs e)
    {
        if (!fieldPanning) return;
        PanFields(e.GetPosition(SourcePreviewBorder));
        e.Handled = true;
    }

    private void PanFields(Point point)
    {
        fieldCenter = new(fieldPanCenter.X - (point.X - fieldPanStart.X) * fieldPanUnits / VideoSurface.Width,
            fieldPanCenter.Y - (point.Y - fieldPanStart.Y) * fieldPanUnits / VideoSurface.Height);
        UpdateFieldView();
    }

    private void FieldPanUp(object sender, MouseButtonEventArgs e)
    {
        if (!fieldPanning || e.ChangedButton is not (MouseButton.Middle or MouseButton.Left)) return;
        EndFieldPan();
        e.Handled = true;
    }

    private void EndFieldPan()
    {
        if (!fieldPanning) return;
        fieldPanning = false;
        BoxCanvas.ReleaseMouseCapture();
        BoxCanvas.Cursor = drawing ? Cursors.Cross : Cursors.Arrow;
    }
}
