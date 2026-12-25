using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;

namespace JamsOverlayTool;

// Integer atlas coordinates, right/bottom exclusive. Source regions are never mutated.
public readonly record struct AtlasRect(int X,int Y,int W,int H)
{
    public int Right => X+W;
    public int Bottom => Y+H;
    public bool Contains(float x,float y) => x>=X && x<Right && y>=Y && y<Bottom;
    internal bool Overlaps(AtlasRect b) => X<b.Right && Right>b.X && Y<b.Bottom && Bottom>b.Y;
    internal AtlasRect Union(AtlasRect b) => new(Math.Min(X,b.X),Math.Min(Y,b.Y),
        Math.Max(Right,b.Right)-Math.Min(X,b.X),Math.Max(Bottom,b.Bottom)-Math.Min(Y,b.Y));
}
public readonly record struct OverlayPiece(AtlasRect Source,AtlasRect Destination,bool Visible=true)
{
    public bool Changed => !Visible || Source!=Destination;
}
public sealed class EditLayout
{
    public const int MaxPieces=512;
    private readonly OverlayPiece[] pieces;
    public int Width { get; }
    public int Height { get; }
    public IReadOnlyList<OverlayPiece> Pieces { get; }
    public bool Changed => pieces.Any(x=>x.Changed);
    private EditLayout(int width,int height,OverlayPiece[] pieces)
    {
        Width=width;Height=height;this.pieces=pieces;Pieces=Array.AsReadOnly(pieces);
    }
    public static EditLayout Detect(string colorPath,string? normalPath=null)
    {
        using var color=OverlayEngine.LoadPng(colorPath);
        using var normal=string.IsNullOrEmpty(normalPath)?null:OverlayEngine.LoadPng(normalPath);
        using var resized=normal is not null&&(normal.Width!=color.Width||normal.Height!=color.Height)
            ?normal.Resize(color.Width,color.Height):null;
        var paired=resized??normal;
        int w=color.Width,h=color.Height;
        var mask=new byte[w*h];
        bool transparent=false,normalTransparent=normal is null;
        for(int y=0;y<h;y++)for(int x=0;x<w;x++)
        {
            var a=color[x,y].A;var b=paired is null?(byte)0:paired[x,y].A;
            transparent|=a<255;normalTransparent|=b<255;
            if(a>0||b>0)mask[y*w+x]=1;
        }
        if(!transparent||!normalTransparent)throw new InvalidDataException("Edit requires transparent color and normal PNGs.");
        // Eight-neighbour flood fill. Merge overlapping padded bounds, keeping detached interior
        // details with a design instead of letting an overlapping rectangle capture them twice.
        var queue=new List<int>();
        var bounds=new List<AtlasRect>();
        for(int i=0;i<mask.Length;i++)
        {
            if(mask[i]!=1)continue;
            int head=0;queue.Clear();queue.Add(i);mask[i]=2;
            int x0=i%w,x1=x0,y0=i/w,y1=y0;
            while(head<queue.Count)
            {
                int pos=queue[head++],x=pos%w,y=pos/w;
                x0=Math.Min(x0,x);x1=Math.Max(x1,x);y0=Math.Min(y0,y);y1=Math.Max(y1,y);
                for(int yy=Math.Max(0,y-1);yy<=Math.Min(h-1,y+1);yy++)
                    for(int xx=Math.Max(0,x-1);xx<=Math.Min(w-1,x+1);xx++)
                    {
                        int n=yy*w+xx;if(mask[n]!=1)continue;
                        mask[n]=2;queue.Add(n);
                    }
            }
            int pad=Math.Max(1,Math.Max(w,h)/1024);
            int l=Math.Max(0,x0-pad),t=Math.Max(0,y0-pad);
            var box=new AtlasRect(l,t,Math.Min(w,x1+1+pad)-l,Math.Min(h,y1+1+pad)-t);
            for(int j=0;j<bounds.Count;)
            {
                if(!box.Overlaps(bounds[j])){j++;continue;}
                box=box.Union(bounds[j]);bounds.RemoveAt(j);j=0;
            }
            bounds.Add(box);
            if(bounds.Count>MaxPieces)throw new InvalidDataException("Too many separate pieces. Try a simpler transparent PNG.");
        }
        if(bounds.Count==0)throw new InvalidDataException("This PNG contains no visible pieces.");
        var result=bounds.OrderBy(b=>b.Y).ThenBy(b=>b.X).Select(b=>new OverlayPiece(b,b)).ToArray();
        return new EditLayout(w,h,result);
    }
    public EditLayout Set(int index,int x,int y,int width,int height,bool visible=true)
    {
        if((uint)index>=(uint)pieces.Length)throw new ArgumentOutOfRangeException(nameof(index));
        width=Math.Clamp(width,1,Width);height=Math.Clamp(height,1,Height);
        x=Math.Clamp(x,0,Width-width);y=Math.Clamp(y,0,Height-height);
        var next=(OverlayPiece[])pieces.Clone();
        next[index]=next[index] with{Destination=new AtlasRect(x,y,width,height),Visible=visible};
        return new EditLayout(Width,Height,next);
    }
    public EditLayout Reset(int index)
    {
        var b=pieces[index].Source;return Set(index,b.X,b.Y,b.W,b.H);
    }
    public EditLayout ResetAll()=>new(Width,Height,pieces.Select(p=>new OverlayPiece(p.Source,p.Source)).ToArray());
    internal AtlasRect Map(AtlasRect r,int width,int height)
    {
        int X(int n)=>(int)Math.Round((double)n*width/Width);
        int Y(int n)=>(int)Math.Round((double)n*height/Height);
        int x=Math.Min(width-1,X(r.X)),y=Math.Min(height-1,Y(r.Y));
        return new(x,y,Math.Clamp(X(r.Right)-x,1,width-x),Math.Clamp(Y(r.Bottom)-y,1,height-y));
    }
    // Apply the same atlas layout to each map. Changed pieces are layered over unmoved artwork.
    // Always read from the original to avoid destructive edits or repeated resampling.
    public PngPixels Apply(PngPixels original,bool normal=false)
    {
        if(!normal&&(original.Width!=Width||original.Height!=Height))
            throw new InvalidDataException("The selected PNG dimensions changed. Reset and reopen Edit preview.");
        int w=original.Width,h=original.Height;
        var output=new PngPixels(w,h,default);
        try
        {
            for(int y=0;y<h;y++)for(int x=0;x<w;x++)output[x,y]=original[x,y];
            foreach(var p in pieces)
            {
                if(!p.Changed)continue;
                var r=Map(p.Source,w,h);
                for(int y=r.Y;y<r.Bottom;y++)for(int x=r.X;x<r.Right;x++)output[x,y]=default;
            }
            foreach(var p in pieces)
            {
                if(!p.Changed||!p.Visible)continue;
                var src=Map(p.Source,w,h);var dst=Map(p.Destination,w,h);
                using var crop=new PngPixels(src.W,src.H,default);
                for(int y=0;y<src.H;y++)for(int x=0;x<src.W;x++)crop[x,y]=original[src.X+x,src.Y+y];
                using var scaled=src.W!=dst.W||src.H!=dst.H?crop.Resize(dst.W,dst.H):null;
                var pixels=scaled??crop;
                for(int y=0;y<dst.H;y++)for(int x=0;x<dst.W;x++)
                {
                    var incoming=pixels[x,y];if(incoming.A==0)continue;
                    var old=output[dst.X+x,dst.Y+y];
                    output[dst.X+x,dst.Y+y]=Over(old,incoming);
                }
            }
            return output;
        }
        catch{output.Dispose();throw;}
    }
    private static Rgba32 Over(Rgba32 old,Rgba32 top)
    {
        if(top.A==255||old.A==0)return top;
        int weight=top.A*255,under=old.A*(255-top.A),total=weight+under;
        byte Mix(byte a,byte b)=>(byte)((a*under+b*weight+total/2)/total);
        return new Rgba32(Mix(old.R,top.R),Mix(old.G,top.G),Mix(old.B,top.B),(byte)((total+127)/255));
    }
}
