using SnapFusion.Core.Geometry;

namespace SnapFusion.Core.Capture;

/// <summary>Optional local geometry pass. Works exclusively on a bounded portion of the frozen BGRA frame.</summary>
public static class PixelRegionFinder
{
    public static IReadOnlyList<PixelRect> Find(CaptureFrame frame, PixelRect limit, PixelPoint point,
        CancellationToken token, bool includeText = false)
    {
        token.ThrowIfCancellationRequested();
        var area = frame.Bounds.Intersect(limit);
        if (!area.Contains(point) || area.Width < 12 || area.Height < 12) return [];
        // For larger cards and off-centre hits the small crop may cut through one or more sides.
        var small = Around(area,point,320,192);
        var matches = Scan(frame, small, point, token, false);
        if (matches.Count > 0) return matches;
        var large = Around(area,point,768,512);
        return large == small && !includeText ? [] : Scan(frame,large,point,token,includeText);
    }

    private static PixelRect Around(PixelRect area, PixelPoint p, int maxWidth, int maxHeight)
    {
        int w=Math.Min(area.Width,maxWidth), h=Math.Min(area.Height,maxHeight);
        return new(Math.Clamp(p.X-w/2, area.X,area.Right-w),Math.Clamp(p.Y-h/2,area.Y,area.Bottom-h),w,h);
    }

    private static int Contrast(byte[] data, int a, int b) =>
        Math.Max(Math.Abs(data[a]-data[b]), Math.Max(Math.Abs(data[a+1]-data[b+1]),Math.Abs(data[a+2]-data[b+2])));

    private static List<PixelRect> Scan(CaptureFrame frame, PixelRect area, PixelPoint p, CancellationToken token, bool text)
    {
        int w=area.Width,h=area.Height;
        int cx=p.X-area.X,cy=p.Y-area.Y;
        var data=frame.Bgra32;
        int origin=(area.Y-frame.Bounds.Y)*frame.Stride+(area.X-frame.Bounds.X)*4;
        // Keep horizontal, vertical and high-contrast text edges in separate bits.
        var edges=new byte[w*h];
        for(int y=1; y<h; y++)
        {
            token.ThrowIfCancellationRequested();
            int index=origin+y*frame.Stride+4;
            for(int x=1; x<w; x++, index+=4)
            {
                int vx=Contrast(data,index,index-4), hy=Contrast(data,index,index-frame.Stride);
                if (vx>=16) edges[y*w+x]|=1;
                if (hy>=16) edges[y*w+x]|=2;
                if (vx>=60 || hy>=60) edges[y*w+x]|=4;
            }
        }

        // Connected edges nominate a box; require support on each of its four sides.
        var pending = new int[w*h];
        var result = new List<PixelRect>();
        int processed = 0;
        for(int seed=0;seed<edges.Length;seed++)
        {
            if ((seed & 4095)==0) token.ThrowIfCancellationRequested();
            if ((edges[seed]&3)==0 || (edges[seed]&8)!=0) continue;
            int start=0,end=1,left=w,right=0,top=h,bottom=0;
            pending[0]=seed; edges[seed]|=8;
            while(start<end)
            {
                if ((processed++ & 1023)==0) token.ThrowIfCancellationRequested();
                int at=pending[start++], y=at/w, x=at-y*w;
                left=Math.Min(left,x); top=Math.Min(top,y);
                right=Math.Max(right,x); bottom=Math.Max(bottom,y);
                for(int row=Math.Max(1,y-1);row<=Math.Min(h-1,y+1);row++)
                for(int col=Math.Max(1,x-1);col<=Math.Min(w-1,x+1);col++)
                {
                    int offset=row*w+col;
                    if ((edges[offset]&3)==0 || (edges[offset]&8)!=0) continue;
                    edges[offset]|=8; pending[end++]=offset;
                }
            }
            if (cx<left || cx>=right || cy<top || cy>=bottom || right-left<18 || bottom-top<17 ||
                left<=1 || top<=1 || right>=w-1 || bottom>=h-1) continue;
            if (!Border(left,top,bottom,1,w) || !Border(right,top,bottom,1,w) ||
                !Border(top,left,right,w,1) || !Border(bottom,left,right,w,1)) continue;
            result.Add(new PixelRect(area.X+left,area.Y+top,right-left,bottom-top));
        }

        bool Border(int side, int begin, int end, int stride, int step)
        {
            int hits=0, bit=stride==1 ? 1 : 2;
            for(int i=begin;i<end;i++)
            {
                int index=side*stride+i*step;
                if (((edges[index]|edges[index-stride]|edges[index+stride])&bit)!=0) hits++;
            }
            return hits*100 >= 60*(end-begin);
        }

        if (result.Count==0 && text)
        {
            // An explicit pixel request may also select an isolated text run or icon.
            // Never substitute a guessed text run for a known control during ordinary hover.
            var block = ContentBlock(edges,w,h,cx,cy);
            if (block is { } b) result.Add(new(area.X+b.X,area.Y+b.Y,b.Width,b.Height));
        }
        return result.Distinct().OrderBy(r=>(long)r.Width*r.Height).Take(12).ToList();
    }

    private static PixelRect? ContentBlock(byte[] edges,int w,int h,int x,int y)
    {
        bool Ink(int a,int b) => (edges[b*w+a]&4)!=0;
        int seedX=-1,seedY=-1,nearest=13*13;
        for(int b=Math.Max(0,y-12);b<=Math.Min(h-1,y+12);b++)
        for(int a=Math.Max(0,x-12);a<=Math.Min(w-1,x+12);a++)
        {
            int d=(a-x)*(a-x)+(b-y)*(b-y);
            if(d<nearest && Ink(a,b)){nearest=d;seedX=a;seedY=b;}
        }
        if(seedX<0)return null;
        int left=seedX,right=seedX,top=seedY,bottom=seedY;
        // Find a line first. Large blank gaps delimit neighbouring toolbar commands.
        for(int pass=0;pass<3;pass++)
        {
            bool Column(int a)
            {
                for(int b=Math.Max(1,top-5);b<=Math.Min(h-1,bottom+5);b++)if(Ink(a,b))return true;
                return false;
            }
            bool Row(int b)
            {
                for(int a=left;a<=right;a++)if(Ink(a,b))return true;
                return false;
            }
            for(int a=left-1;a>=0 && left-a<=8;a--) if(Column(a))left=a;
            for(int a=right+1;a<w && a-right<=8;a++) if(Column(a))right=a;
            for(int b=top-1;b>=0 && top-b<=3;b--) if(Row(b))top=b;
            for(int b=bottom+1;b<h && b-bottom<=3;b++) if(Row(b))bottom=b;
        }
        if(left<=2 || top<=2 || right>=w-3 || bottom>=h-3 || right-left<8 || bottom-top<7 ||
           right-left>480 || bottom-top>120) return null;
        // A label is only the ink inside a command. Allow roughly half an em of
        // whitespace, stopping before the next line or neighbouring icon.
        int inset = Math.Clamp((bottom-top+1)/2,6,12);
        int x1=left,x2=right,y1=top,y2=bottom;
        for(int n=0;n<inset;n++)
        {
            bool IsBlankColumn(int a)
            {
                if(a<0 || a>=w)return false;
                for(int b=y1;b<=y2;b++) if(Ink(a,b))return false;
                return true;
            }
            bool IsBlankRow(int b)
            {
                if(b<0 || b>=h)return false;
                for(int a=x1;a<=x2;a++) if(Ink(a,b))return false;
                return true;
            }
            if (IsBlankColumn(x1-1))x1--;
            if (IsBlankColumn(x2+1))x2++;
            if (IsBlankRow(y1-1))y1--;
            if (IsBlankRow(y2+1))y2++;
        }
        var candidate = PixelRect.FromEdges(x1,y1,x2+1,y2+1);
        return candidate.Contains(new PixelPoint(x,y)) ? candidate : null;
    }
}
