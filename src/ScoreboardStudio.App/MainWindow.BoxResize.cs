using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Shapes;
using ScoreboardStudio.Core;

namespace ScoreboardStudio.App;

public partial class MainWindow
{
    private const double FieldCornerGrabRadius=24;
    private const double FieldEdgeGrabRadius=6;

    [Flags]
    private enum BoxHandle
    {
        Move=0, Left=1, Right=2, Top=4, Bottom=8,
        TopLeft=Top|Left, TopRight=Top|Right, BottomRight=Bottom|Right, BottomLeft=Bottom|Left
    }

    private static Cursor FieldDragCursor(BoxHandle handle) => handle switch
    {
        BoxHandle.Left or BoxHandle.Right => Cursors.SizeWE,
        BoxHandle.Top or BoxHandle.Bottom => Cursors.SizeNS,
        BoxHandle.TopLeft or BoxHandle.BottomRight => Cursors.SizeNWSE,
        BoxHandle.TopRight or BoxHandle.BottomLeft => Cursors.SizeNESW,
        _ => Cursors.SizeAll
    };

    private static bool ContainsPoint(Crop box,Point p) =>
        p.X>=box.X && p.X<=box.X+box.Width && p.Y>=box.Y && p.Y<=box.Y+box.Height;

    private static BoxHandle? HitBox(Crop box,Point p,double toleranceX,double toleranceY)
    {
        // Signed distances to the closest edges. Reserve the center of even a tiny box for moving.
        double left=p.X-box.X, right=box.X+box.Width-p.X, top=p.Y-box.Y, bottom=box.Y+box.Height-p.Y;
        double x=Math.Min(left,right), y=Math.Min(top,bottom);
        var horizontal=left<right ? BoxHandle.Left : BoxHandle.Right;
        var vertical=top<bottom ? BoxHandle.Top : BoxHandle.Bottom;
        if (x >= -toleranceX && x <= Math.Min(toleranceX,box.Width/4) &&
            y >= -toleranceY && y <= Math.Min(toleranceY,box.Height/4))
            return horizontal | vertical;
        const double edgeFraction=FieldEdgeGrabRadius/FieldCornerGrabRadius;
        if (y>=0 && x>=-toleranceX*edgeFraction && x<=Math.Min(toleranceX*edgeFraction,box.Width/4)) return horizontal;
        if (x>=0 && y>=-toleranceY*edgeFraction && y<=Math.Min(toleranceY*edgeFraction,box.Height/4)) return vertical;
        return x>=0 && y>=0 ? BoxHandle.Move : null;
    }

    private (ScoreField? Field, BoxHandle Handle) HitField(Point point, bool onOutput)
    {
        double radius=onOutput ? CompositionUnits(FieldCornerGrabRadius) : CanvasUnits(FieldCornerGrabRadius);
        double tx=radius/(onOutput ? outputSettings.Width : VideoSurface.Width);
        double ty=radius/(onOutput ? outputSettings.Height : VideoSurface.Height);
        BoxHandle? Hit(ScoreField field) => (onOutput ? field.OutputRegion : field.Region) is {} box
            ? HitBox(box,point,tx,ty) : null;

        // Give the selected outline priority even where fields overlap.
        if (Selected is {} active && Hit(active) is {} handle && handle!=BoxHandle.Move) return (active,handle);
        for (int i=fields.Count-1;i>=0;i--)
        {
            if (Hit(fields[i]) is {} hit) return (fields[i],hit);
        }
        return (null,BoxHandle.Move);
    }

    private static Crop ResizeOrMoveBox(Crop box,double dx,double dy,BoxHandle handle,double minWidth,double minHeight,
        Size? proportionalCanvas=null)
    {
        if(handle==BoxHandle.Move)return box with {X=Math.Clamp(box.X+dx,0,1-box.Width),Y=Math.Clamp(box.Y+dy,0,1-box.Height)};
        bool left=handle.HasFlag(BoxHandle.Left),top=handle.HasFlag(BoxHandle.Top);
        bool changeWidth=left || handle.HasFlag(BoxHandle.Right),changeHeight=top || handle.HasFlag(BoxHandle.Bottom);
        double width=box.Width,height=box.Height;
        // A box flush with the canvas can lose a fraction of a pixel to subtraction.
        double maxWidth=left ? box.X+width : Math.Max(width,1-box.X);
        double maxHeight=top ? box.Y+height : Math.Max(height,1-box.Y);
        minWidth=Math.Min(minWidth,width);
        minHeight=Math.Min(minHeight,height);
        if (changeWidth && changeHeight && proportionalCanvas is {} canvas)
        {
            // Project pointer motion onto the original diagonal in pixels. Clamp one
            // scale for both axes so hitting a boundary never distorts the box.
            var diagonal=new Vector(width*canvas.Width,height*canvas.Height);
            var motion=new Vector((left ? -dx : dx)*canvas.Width,(top ? -dy : dy)*canvas.Height);
            double scale=1+Vector.Multiply(motion,diagonal)/diagonal.LengthSquared;
            scale=Math.Clamp(scale,Math.Max(minWidth/width,minHeight/height),Math.Min(maxWidth/width,maxHeight/height));
            width*=scale;
            height*=scale;
        }
        else
        {
            if(changeWidth)width=Math.Clamp(width+(left ? -dx : dx),minWidth,maxWidth);
            if(changeHeight)height=Math.Clamp(height+(top ? -dy : dy),minHeight,maxHeight);
        }
        return new(left ? Math.Max(0,maxWidth-width) : box.X,top ? Math.Max(0,maxHeight-height) : box.Y,width,height);
    }

    private void DrawResizeGrips(Canvas canvas,double x,double y,double width,double height,double units,string color)
    {
        foreach(var corner in new[]{new Point(x,y),new Point(x+width,y),new Point(x+width,y+height),new Point(x,y+height)})
        {
            double radius=7*units;
            var grip=new Ellipse {Width=radius*2,Height=radius*2,Fill=Brush(color),Stroke=Brush("#10251F"),StrokeThickness=2*units,IsHitTestVisible=false};
            Canvas.SetLeft(grip,corner.X-radius);Canvas.SetTop(grip,corner.Y-radius);
            Panel.SetZIndex(grip,100);canvas.Children.Add(grip);
        }
    }
}
