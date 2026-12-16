using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ScoreboardStudio.Core;

namespace ScoreboardStudio.App;

public partial class MainWindow
{
    private async Task CheckDigitShape(string directory)
    {
        void Require(bool condition,string message) { if(!condition) throw new Exception(message); }
        var field=fields[0];FieldList.SelectedItem=field;
        var crop=field.Region;var placement=field.OutputRegion;
        Require(Thickness.Value==(field.Cleanup.StrokeWeight??field.Cleanup.Thickness) &&
            EdgeSmoothing.Value==(field.Cleanup.EdgeSmoothing??(field.Cleanup.Smooth?1:0))*100,
            "Legacy digit shape settings did not populate the sliders.");
        for(int i=0;i<100 && engine.Preview.Source is null;i++) await Task.Delay(50);
        var source=engine.Preview.Source ?? throw new Exception("Missing shape test image.");
        var baseline=fields.Select(f=>f.Cleanup with {}).ToArray();
        Require(Thickness.Minimum==-2 && Thickness.Maximum==10 && Thickness.TickFrequency==.25 &&
            Thickness.SmallChange==.25 && Thickness.IsSnapToTickEnabled,"Digit weight range or precision changed.");
        Thickness.Value=.75;GapClosing.Value=.5;EdgeSmoothing.Value=35;
        Require(field.Cleanup.StrokeWeight==.75 && field.Cleanup.GapClosing==.5 && field.Cleanup.EdgeSmoothing==.35,
            "Shape sliders did not update the selected field.");
        var expected=FrameProcessor.Process(source,field.Region,field.Cleanup);
        bool matched=false;
        for(int i=0;i<100;i++)
        {
            await Task.Delay(50);
            if(engine.Preview.Fields.TryGetValue(field.Id,out var actual) && actual.Pixels.SequenceEqual(expected.Pixels))
            {matched=true;break;}
        }
        Require(matched,"Shape slider changes did not invalidate the still-frame cache.");
        Require(field.Region==crop && field.OutputRegion==placement,"Shape controls changed crop/output position.");
        FieldList.SelectedItem=fields[1];FieldList.SelectedItem=field;
        Require(Thickness.Value==.75 && GapClosing.Value==.5 && EdgeSmoothing.Value==35,"Field selection lost shape settings.");
        LiveClick(this,new());var before=field.Cleanup with {};
        Thickness.Value=2;
        Require(field.Cleanup==before,"Shape editing bypassed live lock.");
        LiveClick(this,new());PopulateInspector();
        RemoveBackground.IsChecked=false;UpdateLayout();
        Require(!DigitShapeControls.IsEnabled,"Shape controls remained enabled with background removal off.");
        RemoveBackground.IsChecked=true;
        Thickness.Value=9.75;
        Require(field.Cleanup.StrokeWeight==9.75,"High fractional weight was clipped.");
        Thickness.Value=10;
        ApplyAllClick(this,new());
        Require(fields.All(f=>f.Cleanup.StrokeWeight==10 && f.Cleanup.GapClosing==.5 && f.Cleanup.EdgeSmoothing==.35),
            "Apply cleanup to all did not copy shape settings.");
        savePath=Path.Combine(directory,"digit-shape.scoreboard.json");Require(SaveSetup(),"Shape setup save failed.");
        OpenLayout(savePath);field=fields[0];FieldList.SelectedItem=field;
        Require(Thickness.Value==10 && GapClosing.Value==.5 && EdgeSmoothing.Value==35 && field.Region==crop && field.OutputRegion==placement,
            "Shape controls or positions did not survive reopening the setup.");

        // Vary only weight so the old and new limits can be compared at the same scale.
        double[] weights=[0,.75,3,6,10];
        const int columnWidth=270;
        int width=weights.Length*columnWidth, height=fields.Count*120+40;
        var visual=new DrawingVisual();
        using(var dc=visual.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(24,32,42)),null,new Rect(0,0,width,height));
            void Text(string text,double x,double y) => dc.DrawText(new FormattedText(text,CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,new Typeface("Segoe UI"),16,Brushes.White,1),new Point(x,y));
            for(int column=0;column<weights.Length;column++)
                Text($"Weight {weights[column]:+0.##;-0.##;0} px",column*columnWidth+20,8);
            for(int i=0;i<fields.Count;i++)
            {
                var f=fields[i];Text(f.Name,20,i*120+42);
                for(int column=0;column<weights.Length;column++)
                {
                    var settings=baseline[i] with {StrokeWeight=weights[column]};
                    var frame=FrameProcessor.Process(source,f.Region,settings);
                    var bitmap=BitmapSource.Create(frame.Width,frame.Height,96,96,PixelFormats.Bgra32,null,frame.Pixels,frame.Stride);
                    double scale=Math.Min((columnWidth-40d)/frame.Width,75d/frame.Height);
                    dc.DrawImage(bitmap,new Rect(column*columnWidth+20,i*120+65,frame.Width*scale,frame.Height*scale));
                }
            }
        }
        var rendered=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);rendered.Render(visual);
        var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(rendered));
        using(var stream=File.Create(Path.Combine(directory,"digit-shape-comparison.png")))png.Save(stream);
        WorkspaceTabs.SelectedIndex=2;Width=1440;Height=940;InspectorScroll.ScrollToBottom();
        await Task.Delay(150);RefreshPreview();UpdateLayout();CaptureWindow(Path.Combine(directory,"digit-shape-controls.png"));
        ResetCleanupClick(this,new());
        Require(field.Cleanup==new Cleanup() && Thickness.Value==0 && GapClosing.Value==0 && EdgeSmoothing.Value==0,
            "Reset cleanup did not restore neutral digit shape.");
    }
}
