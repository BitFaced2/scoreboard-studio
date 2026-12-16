namespace ScoreboardStudio.Core;

// Bright-region grouping only. No digit recognition, model, or external service.
public static class FieldDetector
{
    public sealed record Detection(List<Crop> Regions, string Isolation, int Threshold);

    public static Detection DetectAutomatic(VideoFrame frame)
    {
        var panels = DetectWarmPanels(frame, 170);
        if (panels.Count >= 2) return new(panels, "White highlights", 170);
        var leds = DetectRegions(frame, 125, "Bright colors", true);
        if (leds.Count > 0) return new(ReserveDigitSpace(frame, leds), "Bright colors", 125);
        return new(DetectRegions(frame, 170, "White highlights", false), "White highlights", 170);
    }

    public static List<Crop> Detect(VideoFrame frame, int threshold = 130, string isolation = "Bright colors")
    {
        if (isolation == "White highlights")
        {
            var panels = DetectWarmPanels(frame, threshold);
            if (panels.Count >= 2) return panels;
        }
        if (isolation == "Bright colors")
        {
            var leds = DetectRegions(frame, threshold, isolation, true);
            if (leds.Count > 0) return ReserveDigitSpace(frame, leds);
        }
        return DetectRegions(frame, threshold, isolation, false);
    }

    private static List<Crop> DetectRegions(VideoFrame frame, int threshold, string isolation, bool warmOnly)
    {
        int step = Math.Max(1, frame.Width / 640), w = frame.Width / step, h = frame.Height / step;
        var mask = new bool[w * h];
        for (int y = 0; y < h; y++) for (int x = 0; x < w; x++)
        {
            int p = (y * step * frame.Width + x * step) * 4;
            int b=frame.Pixels[p],g=frame.Pixels[p+1],r=frame.Pixels[p+2];
            mask[y * w + x] = frame.Pixels[p + 3] > 32 && PixelIsolation.Level((byte)b,(byte)g,(byte)r,isolation) >= threshold
                && (!warmOnly || r-g>15 && r-b>45);
        }
        // Integral image makes rectangular dilation O(pixels), independent of radius.
        var integral = new int[(w + 1) * (h + 1)];
        for (int y = 0; y < h; y++)
        {
            int row = 0;
            for (int x = 0; x < w; x++)
            {
                row += mask[y * w + x] ? 1 : 0;
                integral[(y + 1) * (w + 1) + x + 1] = integral[y * (w + 1) + x + 1] + row;
            }
        }
        int rx = Math.Max(3, w / 70), ry = Math.Max(2, h / 55);
        var connected = new bool[w * h];
        for (int y = 0; y < h; y++) for (int x = 0; x < w; x++)
        {
            int x0 = Math.Max(0, x - rx), x1 = Math.Min(w, x + rx + 1), y0 = Math.Max(0, y - ry), y1 = Math.Min(h, y + ry + 1);
            connected[y * w + x] = integral[y1 * (w + 1) + x1] - integral[y0 * (w + 1) + x1] - integral[y1 * (w + 1) + x0] + integral[y0 * (w + 1) + x0] > 0;
        }
        var result = new List<Crop>();
        var queue = new Queue<int>();
        for (int start = 0; start < connected.Length; start++)
        {
            if (!connected[start]) continue;
            connected[start] = false;
            queue.Enqueue(start);
            int minX = w, minY = h, maxX = 0, maxY = 0, lit = 0;
            while (queue.Count > 0)
            {
                int i = queue.Dequeue(), x = i % w, y = i / w;
                if (mask[i]) { minX = Math.Min(minX, x); maxX = Math.Max(maxX, x); minY = Math.Min(minY, y); maxY = Math.Max(maxY, y); lit++; }
                Visit(x - 1, y); Visit(x + 1, y); Visit(x, y - 1); Visit(x, y + 1);
            }
            int width = maxX - minX + 1, height = maxY - minY + 1;
            if (lit < 12 || height < Math.Max(5, h / 60) || width < 3 || width > w * .9 || height > h * .6) continue;
            result.Add(new Crop((minX - 4.0) / w, (minY - 4.0) / h, (width + 8.0) / w, (height + 8.0) / h).Clamp());
        }
        // A narrow digit such as 1 can be separated from its neighbors by more
        // than the dilation radius. Join aligned fragments without spanning the
        // larger gaps between neighboring displays.
        bool merged;
        do
        {
            merged=false;
            for(int a=0;a<result.Count && !merged;a++) for(int b=a+1;b<result.Count;b++)
            {
                var l=result[a].X<result[b].X?result[a]:result[b];
                var r=result[a].X<result[b].X?result[b]:result[a];
                double gap=(r.X-l.X-l.Width)*frame.Width;
                double overlap=(Math.Min(l.Y+l.Height,r.Y+r.Height)-Math.Max(l.Y,r.Y))*frame.Height;
                double minHeight=Math.Min(l.Height,r.Height)*frame.Height,maxHeight=Math.Max(l.Height,r.Height)*frame.Height;
                double maxGap = Math.Min(minHeight * .6, frame.Width * .045);
                // A large, narrow 1 leaves most of its digit cell dark. Its
                // spacing scales with digit height on a close-up board.
                if (Math.Min(l.Width, r.Width) * frame.Width < minHeight * .3)
                    maxGap = Math.Max(maxGap, minHeight * .5);
                if(gap<0 || gap>maxGap || overlap<minHeight*.7 || maxHeight>minHeight*1.6)continue;
                double top=Math.Min(l.Y,r.Y),bottom=Math.Max(l.Y+l.Height,r.Y+r.Height);
                result[a]=new(l.X,top,r.X+r.Width-l.X,bottom-top);result.RemoveAt(b);merged=true;break;
            }
        } while(merged);
        // A small isolated highlight inside a larger group is already covered.
        const double epsilon = 1e-9; // Allow for rounding of shared normalized edges.
        var distinct = result.Where(r => !result.Any(outer =>
            r.Width * r.Height < outer.Width * outer.Height * .1 &&
            r.X >= outer.X && r.Y >= outer.Y && r.X + r.Width <= outer.X + outer.Width + epsilon &&
            r.Y + r.Height <= outer.Y + outer.Height + epsilon));
        return distinct.OrderBy(r => Math.Round(r.Y * 10)).ThenBy(r => r.X).Take(24).ToList();

        void Visit(int x, int y)
        {
            if (x < 0 || y < 0 || x >= w || y >= h) return;
            int i = y * w + x;
            if (!connected[i]) return;
            connected[i] = false; queue.Enqueue(i);
        }
    }

    private static List<Crop> ReserveDigitSpace(VideoFrame frame, List<Crop> regions)
    {
        // Follow each dark display window independently. An unlit leading digit
        // can put the physical divider well away from the gap's midpoint.
        var spans = regions.Select(region =>
        {
            int left = (int)Math.Round(region.X * frame.Width);
            int right = (int)Math.Round((region.X + region.Width) * frame.Width);
            int top=Math.Clamp((int)(region.Y*frame.Height),0,frame.Height-1);
            int bottom=Math.Clamp((int)((region.Y+region.Height)*frame.Height),top+1,frame.Height);
            int limit=(int)((bottom-top)*1.1);
            bool DarkColumn(int x)
            {
                if(x<0 || x>=frame.Width)return false;
                int dark=0,count=0;
                for(int y=top;y<bottom;y+=2) {int p=(y*frame.Width+x)*4;count++;if(Math.Max(frame.Pixels[p],Math.Max(frame.Pixels[p+1],frame.Pixels[p+2]))<105)dark++;}
                return dark>count*.75;
            }
            for (int n = 0; n < limit && DarkColumn(left - 1); n++) left--;
            for (int n = 0; n < limit && DarkColumn(right); n++) right++;
            return (left, right);
        }).ToArray();

        // Split only space claimed by both displays in the same row. Ignore
        // slight vertical overlap from the padding around adjacent rows.
        for (int i = 0; i < regions.Count; i++)
        for (int j = 0; j < regions.Count; j++)
        {
            var a = regions[i];
            var b = regions[j];
            if (a.X + a.Width > b.X || spans[i].right <= spans[j].left) continue;
            double overlap = Math.Min(a.Y + a.Height, b.Y + b.Height) - Math.Max(a.Y, b.Y);
            if (overlap < .25 * Math.Min(a.Height, b.Height)) continue;
            int midpoint = (int)Math.Round((a.X + a.Width + b.X) * frame.Width / 2);
            int split = Math.Clamp(midpoint, spans[j].left, spans[i].right);
            spans[i].right = spans[j].left = split;
        }
        return regions.Select((r, i) => new Crop(spans[i].left / (double)frame.Width, r.Y,
            (spans[i].right - spans[i].left) / (double)frame.Width, r.Height).Clamp()).ToList();
    }

    // Backlit red/amber display windows provide more stable boundaries than lit
    // digits alone, and reserve space for currently unlit digit positions.
    private static List<Crop> DetectWarmPanels(VideoFrame frame, int threshold)
    {
        int step=Math.Max(1,frame.Width/640), w=frame.Width/step,h=frame.Height/step;
        var mask=new bool[w*h];
        for(int y=0;y<h;y++) for(int x=0;x<w;x++)
        {
            int i=(y*step*frame.Width+x*step)*4;
            int b=frame.Pixels[i],g=frame.Pixels[i+1],r=frame.Pixels[i+2];
            mask[y*w+x]=frame.Pixels[i+3]>32 && r>90 && r-g>40 && r-b>60;
        }
        var joined=new bool[mask.Length];
        for(int y=0;y<h;y++) for(int x=0;x<w;x++)
        {
            if(!mask[y*w+x]) continue;
            for(int dy=-2;dy<=2;dy++) for(int dx=-2;dx<=2;dx++)
                if(x+dx>=0 && x+dx<w && y+dy>=0 && y+dy<h) joined[(y+dy)*w+x+dx]=true;
        }
        var result=new List<Crop>();var queue=new Queue<int>();
        for(int start=0;start<joined.Length;start++)
        {
            if(!joined[start]) continue;
            joined[start]=false;queue.Enqueue(start);
            int left=w,top=h,right=0,bottom=0,count=0;
            while(queue.Count>0)
            {
                int i=queue.Dequeue(),x=i%w,y=i/w;
                if(mask[i]) { left=Math.Min(left,x);right=Math.Max(right,x);top=Math.Min(top,y);bottom=Math.Max(bottom,y);count++; }
                Visit(x-1,y);Visit(x+1,y);Visit(x,y-1);Visit(x,y+1);
            }
            int pw=right-left+1,ph=bottom-top+1;
            if(right>=w-1 && pw<w*.06 || left==0 && pw<w*.06) continue;
            if(count<40 || ph<h*.09 || ph>h*.45 || pw<w*.025 || pw>w*.8 || pw/(double)ph>3.5 && ph<h*.16) continue;
            // Sparse LED strokes on a dark face can also form a connected
            // outline. Only a filled backlight gives reliable panel edges.
            if (count < pw * ph * .5) continue;
            AddPanel(left,top,right,bottom,0);
        }
        return result.OrderBy(r=>Math.Round(r.Y*10)).ThenBy(r=>r.X).Take(24).ToList();

        void AddPanel(int left,int top,int right,int bottom,int depth)
        {
            // Refine each band's colored boundary after splitting a merged label
            // and score window. This does not assume a sport or field location.
            int refinedLeft=w,refinedTop=h,refinedRight=0,refinedBottom=0;
            for(int y=top;y<=bottom;y++) for(int x=left;x<=right;x++)
                if(mask[y*w+x]) { refinedLeft=Math.Min(refinedLeft,x);refinedRight=Math.Max(refinedRight,x);refinedTop=Math.Min(refinedTop,y);refinedBottom=Math.Max(refinedBottom,y); }
            left=refinedLeft;right=refinedRight;top=refinedTop;bottom=refinedBottom;
            int pw=right-left+1,ph=bottom-top+1;
            if(ph<h*.09 || pw<3 || pw/(double)ph>3.5 && ph<h*.16) return;
            if(depth<3)
            {
                int previous=-1;
                for(int y=top;y<=bottom;y++)
                {
                    int lit=0;
                    for(int x=left;x<=right;x++)
                    { int p=(y*step*frame.Width+x*step)*4;if(PixelIsolation.Level(frame.Pixels[p],frame.Pixels[p+1],frame.Pixels[p+2],"White highlights")>threshold) lit++; }
                    if(lit<Math.Max(2,pw/50)) continue;
                    if(previous>=0 && y-previous>Math.Max(8,h*.025))
                    {
                        int cut=(y+previous)/2;
                        AddPanel(left,top,right,cut,depth+1);AddPanel(left,cut+1,right,bottom,depth+1);return;
                    }
                    previous=y;
                }
            }
            // Find large gaps between bright digit groups inside a shared panel
            // (for example player number and player fouls). Keep blank margins.
            var columns=new List<int>();
            for(int x=left;x<=right;x++)
            {
                int bright=0;
                for(int y=top;y<=bottom;y++)
                {
                    int i=(y*step*frame.Width+x*step)*4;
                    if(PixelIsolation.Level(frame.Pixels[i],frame.Pixels[i+1],frame.Pixels[i+2],"White highlights")>threshold) bright++;
                }
                if(bright>=Math.Max(2,ph/15)) columns.Add(x);
            }
            if(columns.Count<3) return;
            var cuts=new List<int> { left };
            for(int i=1;i<columns.Count;i++)
                if(columns[i]-columns[i-1]>Math.Max(12,ph*.45)) cuts.Add((columns[i]+columns[i-1])/2);
            cuts.Add(right+1);
            for(int i=0;i<cuts.Count-1;i++)
                result.Add(new Crop(cuts[i]/(double)w,top/(double)h,(cuts[i+1]-cuts[i])/(double)w,ph/(double)h).Clamp());
        }
        void Visit(int x,int y)
        {
            if(x<0 || y<0 || x>=w || y>=h) return;
            int i=y*w+x;if(!joined[i]) return;joined[i]=false;queue.Enqueue(i);
        }
    }
}
