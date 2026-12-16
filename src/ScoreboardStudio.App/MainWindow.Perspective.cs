using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using ScoreboardStudio.Core;

namespace ScoreboardStudio.App;

public partial class MainWindow
{
    private VideoFrame? perspectiveFrame;
    private int selectedCorner;
    private NormalPoint cornerStart;
    private static VideoFrame LoadImage(string path)
    {
        var decoder = BitmapDecoder.Create(new Uri(System.IO.Path.GetFullPath(path)), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var original = decoder.Frames[0];
        if (original.PixelWidth > 8192 || original.PixelHeight > 4320)
            throw new InvalidDataException("Use an image no larger than 8192 × 4320.");
        var converted = new FormatConvertedBitmap(original, PixelFormats.Bgra32, null, 0);
        var pixels = new byte[converted.PixelWidth * converted.PixelHeight * 4];
        converted.CopyPixels(pixels, converted.PixelWidth * 4, 0);
        return new(converted.PixelWidth, converted.PixelHeight, pixels);
    }

    private void OpenLayout(string path)
    {
        var layout = Layout.Load(path);
        string? mediaPath = layout.VideoPath ?? layout.ImagePath;
        if (!string.IsNullOrWhiteSpace(mediaPath))
            mediaPath = System.IO.Path.GetFullPath(mediaPath, System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path))!);
        bool missing = mediaPath is not null && !File.Exists(mediaPath);
        // Decode images before changing the existing setup, so an invalid image
        // does not discard the operator's current source or geometry.
        VideoFrame? image = mediaPath is not null && !missing && layout.VideoPath is null ? LoadImage(mediaPath) : null;
        CancelDetection(); // Even an intentionally empty saved layout belongs to the operator.
        EndPerspectiveEditing();
        ResetStabilization();
        output = false; OutputButton.Content = "Start NDI outputs"; generation++;
        // Digit appearance is authoritative, including for setups with legacy output tints.
        fields.Clear(); foreach (var field in layout.Fields) { field.OutputColor=null; fields.Add(field); }
        RestoreOutput(layout,path);
        perspective = layout.Perspective with { };
        if (mediaPath is not null)
        {
            if (missing) SwitchSource("None");
            else if (image is not null) { SwitchSource("Image",image:image); stillPath=mediaPath; }
            else LoadMedia(mediaPath);
        }
        else if (layout.SourceName is not null)
        {
            SwitchSource("None");
            SourceCombo.SelectedItem = SourceCombo.Items.Cast<NdiSource>().FirstOrDefault(s => s.Name == layout.SourceName);
        }
        suggestions.Clear(); beforeDetection = null; beforeDetectionPerspective = null; UndoDetection.Content = "Undo detection";
        AcceptDetection.Visibility = UndoDetection.Visibility = Visibility.Collapsed;
        savePath = path; setupName = layout.Name; dirty = false;
        SetupTitle.Text = setupName + " • Saved";
        DetectionIsolation.SelectedIndex = fields.FirstOrDefault()?.Cleanup.Isolation == "White highlights" ? 1 : 0;
        DetectionThreshold.Value = fields.FirstOrDefault()?.Cleanup.Threshold ?? 130;
        SyncFields(); PopulateInspector(); UpdatePerspectiveStatus(); PushPlan();
        CancelDetection();
        DetectionHint.Text="";
        Notice.Text = missing ? "Setup loaded. Use Load image or video to locate the missing file: " + mediaPath
            : layout.SourceName is not null ? $"Setup loaded. Connect to {layout.SourceName}, then review the crops."
            : "Setup loaded. Review the fields before starting outputs.";
    }

    private void UpdateFieldToolsHeight() =>
        FieldToolsScroll.MaxHeight = EditingPerspective ? 245 : Math.Clamp(WorkspaceTabs.ActualHeight*.25,110,220);

    private void PerspectiveClick(object sender, RoutedEventArgs e)
    {
        if (locked || engine.Preview.RawSource is not { } frame || !engine.Preview.Healthy)
        { Notice.Text = "Connect a source or load an image or video before adjusting perspective."; return; }
        if (EditingPerspective) { EndPerspectiveEditing(); return; }
        CameraSection.IsExpanded = true;
        FieldToolGroups.Columns = 1;
        DetectionSection.Visibility = Visibility.Collapsed;
        CancelDetection();
        perspectiveFrame=frame;
        ResetFieldZoom();
        KeepPerspectiveFields.IsEnabled = fields.Count > 0;
        KeepPerspectiveFields.IsChecked = fields.Count > 0;
        selectedCorner=0;
        output = false; OutputButton.Content = "Start NDI outputs";
        drawing = false; draft = null; DrawButton.Content = "+ Draw a field";
        suggestions.Clear(); AcceptDetection.Visibility = Visibility.Collapsed;
        perspectiveDraft = perspective.Enabled ? perspective with { } : new() {
            Enabled=true, Width=Math.Min(frame.Width,4096), Height=Math.Min(frame.Height,2160),
            TopLeft=new(.05,.05),TopRight=new(.95,.05),BottomRight=new(.95,.95),BottomLeft=new(.05,.95)
        };
        PerspectiveWidth.Text = perspectiveDraft.Width.ToString(); PerspectiveHeight.Text = perspectiveDraft.Height.ToString();
        PerspectiveControls.Visibility = Visibility.Visible;
        DetectionOptions.Visibility = DetectionHint.Visibility = DetectButton.Visibility = Visibility.Collapsed;
        StabilizeButton.IsEnabled=ReferenceButton.IsEnabled=false;
        CameraActions.Visibility = FieldIntro.Visibility = ZoomSelectedFieldButton.Visibility = Visibility.Collapsed;
        UpdateFieldToolsHeight();
        FieldToolsScroll.ScrollToTop();
        DetectButton.IsEnabled = DetectionOptions.IsEnabled = FieldActions.IsEnabled = Inspector.IsEnabled = FieldList.IsEnabled = SourceControls.IsEnabled = false;
        WorkspaceTabs.SelectedIndex = 0;
        UpdateLayout();
        Notice.Text = "Mark the board's four corners. Preview the result before applying. Uncheck Keep existing fields to run detection again.";
        PushPlan(); RefreshPreview(); RenderBoxes();
    }

    private PerspectiveSettings? ReadPerspectiveDraft()
    {
        if (perspectiveDraft is null || locked) return null;
        if (!int.TryParse(PerspectiveWidth.Text, out int width) || !int.TryParse(PerspectiveHeight.Text, out int height))
        { Notice.Text = "Enter whole numbers for the corrected width and height."; return null; }
        var candidate = perspectiveDraft with { Width = width, Height = height, Enabled = true };
        if (!candidate.IsValid(out string reason)) { Notice.Text = reason; return null; }
        return candidate;
    }

    private void MatchBoardSizeClick(object sender, RoutedEventArgs e)
    {
        if (perspectiveFrame is null || perspectiveDraft is null) return;
        var size = BoardSize(perspectiveFrame, perspectiveDraft);
        PerspectiveWidth.Text = size.Width.ToString();
        PerspectiveHeight.Text = size.Height.ToString();
    }

    private List<ScoreField>? ProjectFields(PerspectiveSettings candidate)
    {
        if (KeepPerspectiveFields.IsChecked != true || fields.Count == 0) return null;
        var kept = new List<ScoreField>();
        foreach (var field in fields)
        {
            if (PerspectiveTransform.MapCrop(field.Region, perspective, candidate) is not {} region) continue;
            var copy = field.Snapshot();
            copy.Region = region;
            kept.Add(copy);
        }
        return kept;
    }

    private void PreviewPerspectiveClick(object sender, RoutedEventArgs e)
    {
        if (perspectiveFrame is null || ReadPerspectiveDraft() is not {} candidate) return;
        CreatePerspectivePreview(perspectiveFrame, candidate).ShowDialog();
    }

    private Window CreatePerspectivePreview(VideoFrame source, PerspectiveSettings candidate)
    {
        var projected = ProjectFields(candidate);
        var frame = PerspectiveTransform.Apply(source, candidate);
        var canvas = new Canvas { Width=frame.Width, Height=frame.Height, Background=new ImageBrush(Bitmap(frame)) };
        foreach (var field in projected ?? [])
        {
            var r = field.Region;
            var box = new Rectangle { Width=r.Width*frame.Width, Height=r.Height*frame.Height,
                Stroke=Brush("#62F0C5"), StrokeThickness=Math.Max(1, frame.Width/650d) };
            Canvas.SetLeft(box, r.X*frame.Width); Canvas.SetTop(box, r.Y*frame.Height);
            canvas.Children.Add(box);
        }
        var summary = projected is null ? "Find fields on apply" : $"Keep {projected.Count} of {fields.Count} fields";
        if (projected is not null && projected.Count < fields.Count)
            summary += " - outside or barely overlapping: " + ExcludedFields(projected);
        var preview = new Window { Owner=this, WindowStartupLocation=WindowStartupLocation.CenterOwner,
            Width=Math.Min(ActualWidth*.9,1200), Height=Math.Min(ActualHeight*.9,800),
            Background=Brush("#10161E"), Content=new Viewbox { Child=canvas },
            Title=$"Keystone preview - {frame.Width} x {frame.Height} - {summary}" };
        preview.KeyDown += (_,args) => { if (args.Key == System.Windows.Input.Key.Escape) preview.Close(); };
        return preview;
    }

    private void ApplyPerspectiveClick(object sender, RoutedEventArgs e)
    {
        if (ReadPerspectiveDraft() is {} candidate) CommitPerspective(candidate);
    }

    private void CancelPerspectiveClick(object sender, RoutedEventArgs e)
    { EndPerspectiveEditing(); Notice.Text = "Perspective edits canceled. Your previous correction is unchanged. Outputs remain stopped."; }

    private void ResetPerspectiveClick(object sender, RoutedEventArgs e) => CommitPerspective(new());

    private string ExcludedFields(List<ScoreField> kept) =>
        string.Join(", ", fields.ExceptBy(kept.Select(f=>f.Id), f=>f.Id).Select(f=>f.Name));

    private void CommitPerspective(PerspectiveSettings candidate)
    {
        if (locked || perspectiveFrame is not {} frame) return;
        var retained = ProjectFields(candidate);
        var previousPerspective = perspective with { };
        perspective = candidate;
        ResetStabilization(); EndPerspectiveEditing();
        if (retained is null) Changed();
        perspectiveDetectionTask = ReevaluatePerspectiveFields(frame, previousPerspective, retained);
    }

    private void EndPerspectiveEditing()
    {
        dragging = false; cornerDragging = -1; BoxCanvas.ReleaseMouseCapture(); perspectiveDraft = null;perspectiveFrame=null;
        PerspectiveControls.Visibility = Visibility.Collapsed;
        CameraActions.Visibility = FieldIntro.Visibility = ZoomSelectedFieldButton.Visibility = Visibility.Visible;
        UpdateFieldToolsHeight();
        FieldToolGroups.Columns = 2;
        DetectionSection.Visibility = Visibility.Visible;
        DetectionOptions.Visibility = DetectionHint.Visibility = DetectButton.Visibility = Visibility.Visible;
        DetectButton.IsEnabled = DetectionOptions.IsEnabled = FieldActions.IsEnabled = SourceControls.IsEnabled = !locked;
        FieldList.IsEnabled = true; Inspector.IsEnabled = !locked && Selected is not null;
        StabilizeButton.IsEnabled=!locked;ReferenceButton.IsEnabled=!locked && stabilization.Enabled;
        UpdatePerspectiveStatus(); RenderBoxes();
    }

    private void UpdatePerspectiveStatus() => PerspectiveStatus.Text = perspective.Enabled
        ? $"Perspective on • {perspective.Width} × {perspective.Height} • Applied before cropping" : "Perspective correction off";

    private void KeepPerspectiveFieldsChanged(object sender, RoutedEventArgs e)
    {
        if (EditingPerspective) RenderBoxes();
    }

    private void DrawPerspectiveFields(PerspectiveSettings candidate)
    {
        if (ProjectFields(candidate) is not { } projected)
        {
            PerspectiveStatus.Text = "Apply will scan the corrected view for fields.";
            return;
        }

        var kept = projected.Select(f => f.Id).ToHashSet();
        var green = Brush("#78F58C");
        var red = Brush("#FF7979");
        double thickness = CanvasUnits(2);
        foreach (var field in fields)
        {
            bool retain = kept.Contains(field.Id);
            var outline = new Polygon { Stroke = retain ? green : red, StrokeThickness = thickness,
                IsHitTestVisible = false, Tag = field.Id };
            if (!retain) outline.StrokeDashArray = [4, 2];
            foreach (var p in PerspectiveTransform.CameraCorners(field.Region, perspective))
                outline.Points.Add(new(p.X * VideoSurface.Width, p.Y * VideoSurface.Height));
            BoxCanvas.Children.Add(outline);
        }

        PerspectiveStatus.Inlines.Clear();
        PerspectiveStatus.Inlines.Add(new Run($"Solid green · {projected.Count} kept") { Foreground = green });
        PerspectiveStatus.Inlines.Add(new Run($"     Dashed red · {fields.Count - projected.Count} excluded") { Foreground = red });
    }

    private void DrawPerspectiveCorners()
    {
        if (perspectiveDraft is null) return;
        double width = VideoSurface.Width, height = VideoSurface.Height;
        var corners = perspectiveDraft.Corners();
        bool valid = perspectiveDraft.IsValid(out var reason);
        var color = Brush(valid ? "#62F0C5" : "#FF8B8B");
        var polygon = new Polygon { Stroke=color, StrokeThickness=CanvasUnits(2), Fill=new SolidColorBrush(Color.FromArgb(30,30,255,180)), IsHitTestVisible=false };
        foreach (var corner in corners) polygon.Points.Add(new(corner.X*width, corner.Y*height));
        BoxCanvas.Children.Add(polygon);
        if (valid) DrawPerspectiveFields(perspectiveDraft);
        else PerspectiveStatus.Text = reason;
        for (int i=0; i<4; i++)
        {
            double x=corners[i].X*width, y=corners[i].Y*height, radius=CanvasUnits(7);
            var grip = new Ellipse { Width=radius*2,Height=radius*2,Fill=color,Stroke=Brush(i==selectedCorner?"#FFFFFF":"#10251F"),StrokeThickness=CanvasUnits(2),Tag=i,Cursor=System.Windows.Input.Cursors.SizeAll };
            Canvas.SetLeft(grip,x-radius); Canvas.SetTop(grip,y-radius); BoxCanvas.Children.Add(grip);
        }
    }
    private double CanvasUnits(double pixels)
    {
        if(!IsAncestorOf(BoxCanvas))return pixels*2;
        var transform=BoxCanvas.TransformToAncestor(this);
        var a=transform.Transform(new Point(0,0));var b=transform.Transform(new Point(1,0));
        return pixels/Math.Max(.01,Math.Abs(b.X-a.X));
    }
    private void MoveCorner(int index,Core.NormalPoint point)
    {
        if(perspectiveDraft is null)return;
        switch(index) {case 0:perspectiveDraft.TopLeft=point;break;case 1:perspectiveDraft.TopRight=point;break;case 2:perspectiveDraft.BottomRight=point;break;case 3:perspectiveDraft.BottomLeft=point;break;}
        RenderBoxes();
    }
    private void CornerKeyDown(object sender,System.Windows.Input.KeyEventArgs e)
    {
        if(!EditingPerspective || locked)return;
        var p=perspectiveDraft!.Corners()[selectedCorner];
        double step=System.Windows.Input.Keyboard.Modifiers.HasFlag(System.Windows.Input.ModifierKeys.Shift)?10:1;
        double dx=e.Key==System.Windows.Input.Key.Left?-step:e.Key==System.Windows.Input.Key.Right?step:0;
        double dy=e.Key==System.Windows.Input.Key.Up?-step:e.Key==System.Windows.Input.Key.Down?step:0;
        if(dx==0&&dy==0)return;
        MoveCorner(selectedCorner,new(Math.Clamp(p.X+dx/VideoSurface.Width,0,1),Math.Clamp(p.Y+dy/VideoSurface.Height,0,1)));e.Handled=true;
    }
}
