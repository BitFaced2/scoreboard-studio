using System.Buffers;

namespace ScoreboardStudio.Core;

// Integrate the full source footprint when shrinking. Keep colors premultiplied
// until compositing so invisible background colors cannot fringe the digits.
internal static class AreaResampling
{
    private readonly record struct Tap(int Index, double Weight);

    private static Tap[][] Axis(int first, int count, int sourceSize, double origin, double extent)
    {
        double scale=sourceSize/extent;
        var result=new Tap[count][];
        for(int i=0;i<count;i++)
        {
            if(scale<=1)
            {
                double at=Math.Clamp((first+i+.5-origin)*scale-.5,0,sourceSize-1);
                int low=(int)at;double fraction=at-low;
                result[i]=[new(low,1-fraction),new(Math.Min(sourceSize-1,low+1),fraction)];
            }
            else
            {
                double start=(first+i-origin)*scale,end=start+scale;
                int low=(int)Math.Floor(start),high=(int)Math.Ceiling(end);
                var taps=new Tap[high-low];
                for(int j=low;j<high;j++)
                    taps[j-low]=new(Math.Clamp(j,0,sourceSize-1),(Math.Min(end,j+1)-Math.Max(start,j))/scale);
                result[i]=taps;
            }
        }
        return result;
    }

    internal static void Composite(VideoFrame source,VideoFrame target,double left,double top,double w,double h,
        int x0,int x1,int y0,int y1,bool tint,byte red,byte green,byte blue)
    {
        int width=x1-x0,height=y1-y0;
        var columns=Axis(x0,width,source.Width,left,w);
        var rows=Axis(y0,height,source.Height,top,h);
        // Filter the shrinking axis first. Mixed stretch/shrink never allocates
        // an intermediate larger than the source image.
        bool horizontalFirst=(long)width*source.Height <= (long)height*source.Width;
        var first=horizontalFirst?columns:rows;
        int fixedCount=horizontalFirst?source.Height:source.Width;
        int length=checked(fixedCount*first.Length*4);
        var intermediate=ArrayPool<double>.Shared.Rent(length);
        try
        {
            Parallel.For(0,fixedCount,fixedIndex=>
            {
                for(int i=0;i<first.Length;i++)
                {
                    double b=0,g=0,r=0,a=0;
                    foreach(var tap in first[i])
                    {
                        int p=(horizontalFirst?fixedIndex*source.Width+tap.Index:tap.Index*source.Width+fixedIndex)*4;
                        double coverage=source.Pixels[p+3]/255.0*tap.Weight;
                        a+=coverage;b+=source.Pixels[p]*coverage;g+=source.Pixels[p+1]*coverage;r+=source.Pixels[p+2]*coverage;
                    }
                    int dest=(fixedIndex*first.Length+i)*4;
                    intermediate[dest]=b;intermediate[dest+1]=g;intermediate[dest+2]=r;intermediate[dest+3]=a;
                }
            });
            Parallel.For(0,height,y=>
            {
                for(int x=0;x<width;x++)
                {
                    double b=0,g=0,r=0,a=0;
                    foreach(var tap in horizontalFirst?rows[y]:columns[x])
                    {
                        int p=(horizontalFirst?tap.Index*width+x:tap.Index*height+y)*4;
                        b+=intermediate[p]*tap.Weight;g+=intermediate[p+1]*tap.Weight;
                        r+=intermediate[p+2]*tap.Weight;a+=intermediate[p+3]*tap.Weight;
                    }
                    a=Math.Clamp(a,0,1);if(a<=0)continue;
                    if(tint){b=blue*a;g=green*a;r=red*a;}
                    int dest=((y+y0)*target.Width+x+x0)*4;
                    double background=target.Pixels[dest+3]/255.0*(1-a),combined=a+background;
                    target.Pixels[dest]=Byte((b+target.Pixels[dest]*background)/combined);
                    target.Pixels[dest+1]=Byte((g+target.Pixels[dest+1]*background)/combined);
                    target.Pixels[dest+2]=Byte((r+target.Pixels[dest+2]*background)/combined);
                    target.Pixels[dest+3]=Byte(combined*255);
                }
            });
        }
        finally { ArrayPool<double>.Shared.Return(intermediate); }
    }

    private static byte Byte(double value)=>(byte)Math.Clamp((int)Math.Round(value),0,255);
}
