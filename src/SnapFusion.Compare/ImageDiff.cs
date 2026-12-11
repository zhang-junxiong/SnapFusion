namespace SnapFusion.Compare;

/// <summary>Deterministic decoded-BGRA comparison; integer translation only, no semantic matching or resampling of input.</summary>
public static class ImageDiff
{
    public static ComparisonResult Compare(ReadOnlyMemory<byte> a,int aw,int ah,ReadOnlyMemory<byte> b,int bw,int bh,
        ComparisonOptions options,CancellationToken cancellationToken=default)
    {
        ImageRegistration.ValidateInput(aw,ah,a.Length);ImageRegistration.ValidateInput(bw,bh,b.Length);
        var layout=ImageRegistration.Resolve(aw,ah,bw,bh,options);cancellationToken.ThrowIfCancellationRequested();
        int width=layout.Width*(options.Mode==ComparisonMode.SideBySide?2:1),height=layout.Height;
        byte[] output=new byte[checked(width*height*4)];long changed=0,compared=0;int maximum=0;
        int split=(int)Math.Round(layout.Width*options.Split);
        var regions = options.IgnoredRegions;
        bool[]? ignored = regions is { Length: > 0 } ? new bool[layout.Width] : null;
        for(int y=0;y<height;y++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (ignored is not null)
            {
                Array.Clear(ignored);
                foreach (var region in regions!)
                {
                    int row = y - layout.AY - region.Y;
                    if (row < 0 || row >= region.Height) continue;
                    int left = Math.Max(0, region.X + layout.AX);
                    int right = Math.Min(layout.Width, region.X + layout.AX + region.Width);
                    if (right > left) Array.Fill(ignored, true, left, right - left);
                }
            }
            for(int x=0;x<layout.Width;x++)
            {
                var pa=Sample(a.Span,aw,ah,x-layout.AX,y-layout.AY);var pb=Sample(b.Span,bw,bh,x-layout.BX,y-layout.BY);
                int delta=Delta(pa,pb);bool different=pa.Present!=pb.Present||delta>options.Threshold;
                bool excluded = ignored is not null && ignored[x];
                if(!excluded && (pa.Present||pb.Present)){compared++;if(different)changed++;maximum=Math.Max(maximum,delta);}
                byte background=(byte)(((x/16+y/16)&1)==0?238:216);
                var ca=Visible(pa,background);var cb=Visible(pb,background);
                int offset=(y*width+x)*4;
                switch(options.Mode)
                {
                    case ComparisonMode.SideBySide:Write(output,offset,ca);Write(output,offset+layout.Width*4,cb);break;
                    case ComparisonMode.Overlay:Write(output,offset,new((byte)Math.Round(ca.B*(1-options.Opacity)+cb.B*options.Opacity),
                        (byte)Math.Round(ca.G*(1-options.Opacity)+cb.G*options.Opacity),(byte)Math.Round(ca.R*(1-options.Opacity)+cb.R*options.Opacity),255,true));break;
                    case ComparisonMode.Swipe:Write(output,offset,x<split?ca:cb);break;
                    case ComparisonMode.Difference:
                        byte gray=(byte)((((ca.R*77+ca.G*150+ca.B*29)>>8)+3*255)/4);
                        if (excluded) gray = (byte)(((x + y) % 8 < 2) ? 150 : 214);
                        Write(output,offset,different && !excluded ? new(48,48,230,255,true) : new(gray,gray,gray,255,true));break;
                }
            }
        }
        var metrics=new ComparisonMetrics(layout.Width,layout.Height,width,height,layout.OffsetX,layout.OffsetY,changed,compared,maximum);
        if(options.PreviewEdge==0||Math.Max(width,height)<=options.PreviewEdge)return new(width,height,output,metrics);
        double ratio=(double)options.PreviewEdge/Math.Max(width,height);int pw=Math.Max(1,(int)(width*ratio)),ph=Math.Max(1,(int)(height*ratio));
        byte[] preview=new byte[pw*ph*4];
        for(int y=0;y<ph;y++)
        {
            cancellationToken.ThrowIfCancellationRequested();int sy=Math.Min(height-1,(int)((y+.5)*height/ph));
            for(int x=0;x<pw;x++){int sx=Math.Min(width-1,(int)((x+.5)*width/pw));output.AsSpan((sy*width+sx)*4,4).CopyTo(preview.AsSpan((y*pw+x)*4));}
        }
        System.Security.Cryptography.CryptographicOperations.ZeroMemory(output);
        return new(pw,ph,preview,metrics);
    }
    private readonly record struct Pixel(byte B,byte G,byte R,byte A,bool Present);
    private static Pixel Sample(ReadOnlySpan<byte> pixels,int width,int height,int x,int y)
    {if(x<0||y<0||x>=width||y>=height)return default;int p=(y*width+x)*4;return new(pixels[p],pixels[p+1],pixels[p+2],pixels[p+3],true);}
    private static int Premultiply(byte color,byte alpha)=>(color*alpha+127)/255;
    private static int Delta(Pixel a,Pixel b)=>a.Present!=b.Present?255:Math.Max(Math.Abs(a.A-b.A),Math.Max(
        Math.Abs(Premultiply(a.R,a.A)-Premultiply(b.R,b.A)),Math.Max(Math.Abs(Premultiply(a.G,a.A)-Premultiply(b.G,b.A)),Math.Abs(Premultiply(a.B,a.A)-Premultiply(b.B,b.A)))));
    private static Pixel Visible(Pixel p,byte background)=>new(Composite(p.B,p.A,background),Composite(p.G,p.A,background),Composite(p.R,p.A,background),255,true);
    private static byte Composite(byte color,byte alpha,byte background)=>(byte)((color*alpha+background*(255-alpha)+127)/255);
    private static void Write(byte[] output,int offset,Pixel p){output[offset]=p.B;output[offset+1]=p.G;output[offset+2]=p.R;output[offset+3]=255;}
}
