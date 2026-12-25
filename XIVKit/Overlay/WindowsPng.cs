using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

namespace JamsOverlayTool;

public readonly record struct Rgba32(byte R,byte G,byte B,byte A);
public sealed class PngPixels : IDisposable
{
    private byte[] bytes;
    public int Width { get; }
    public int Height { get; }
    private const PixelFormat Format=PixelFormat.Format32bppArgb;
    public PngPixels(int width,int height,Rgba32 color)
    {
        if(width<1||height<1||width>OverlayEngine.Limit||height>OverlayEngine.Limit)
            throw new InvalidDataException("Invalid PNG size.");
        Width=width; Height=height;
        bytes=new byte[checked(width*height*4)];
        if(color!=default)
            for(int i=0;i<bytes.Length;i+=4) {bytes[i]=color.B;bytes[i+1]=color.G;bytes[i+2]=color.R;bytes[i+3]=color.A;}
    }
    public Rgba32 this[int x,int y]
    {
        get { int i=(y*Width+x)*4;return new(bytes[i+2],bytes[i+1],bytes[i],bytes[i+3]); }
        set { int i=(y*Width+x)*4;bytes[i]=value.B;bytes[i+1]=value.G;bytes[i+2]=value.R;bytes[i+3]=value.A; }
    }
    internal static PngPixels Decode(Stream stream,int width,int height)
    {
        using var bitmap=new Bitmap(stream,false);
        if(bitmap.RawFormat.Guid!=ImageFormat.Png.Guid || bitmap.Width!=width || bitmap.Height!=height)
            throw new InvalidDataException("PNG dimensions or format did not match its header.");
        var pixels=new PngPixels(width,height,default);
        Transfer(bitmap,pixels.bytes,true);
        return pixels;
    }
    public void Save(Stream stream)
    {
        using var bitmap=new Bitmap(Width,Height,Format);
        Transfer(bitmap,bytes,false);
        bitmap.Save(stream,ImageFormat.Png);
    }
    private static void Transfer(Bitmap bitmap,byte[] buffer,bool read)
    {
        int rowBytes=checked(bitmap.Width*4);
        var data=bitmap.LockBits(new Rectangle(0,0,bitmap.Width,bitmap.Height),read?ImageLockMode.ReadOnly:ImageLockMode.WriteOnly,Format);
        try {
            if(Math.Abs((long)data.Stride)<rowBytes) throw new InvalidDataException("Invalid PNG row width.");
            for(int y=0;y<bitmap.Height;y++)
            {
                IntPtr row=IntPtr.Add(data.Scan0,checked(y*data.Stride));
                if(read) Marshal.Copy(row,buffer,y*rowBytes,rowBytes);
                else Marshal.Copy(buffer,y*rowBytes,row,rowBytes);
            }
        }finally{bitmap.UnlockBits(data);}
    }
    private static byte Byte(double n)=>(byte)Math.Clamp((int)Math.Round(n,MidpointRounding.AwayFromZero),0,255);

    // Separable triangle sampling with an expanded kernel for downsampling.
    // Filter premultiplied samples so RGB in fully transparent pixels cannot bleed into a visible edge.
    internal PngPixels Resize(int width,int height)
    {
        PngPixels? intermediate=null;
        try{
            if(width!=Width) intermediate=ResizeAxis(width,true);
            if(height!=Height) return (intermediate??this).ResizeAxis(height,false);
            var result=intermediate??throw new InvalidOperationException("Resize needs different dimensions.");
            intermediate=null;
            return result;
        }finally{intermediate?.Dispose();}
    }
    private PngPixels ResizeAxis(int length,bool horizontal)
    {
        int source=horizontal?Width:Height, other=horizontal?Height:Width;
        var output=new PngPixels(horizontal?length:Width,horizontal?Height:length,default);
        double ratio=(double)source/length, radius=Math.Max(1,ratio);
        for(int x=0;x<length;x++)
        {
            double center=(x+.5)*ratio-.5;
            int lo=Math.Max(0,(int)Math.Ceiling(center-radius)), hi=Math.Min(source-1,(int)Math.Floor(center+radius));
            var weights=new double[hi-lo+1];
            double total=0;
            for(int j=lo;j<=hi;j++) total+=weights[j-lo]=Math.Max(0,1-Math.Abs(j-center)/radius);
            for(int y=0;y<other;y++)
            {
                double a=0,r=0,g=0,b=0;
                for(int j=lo;j<=hi;j++)
                {
                    var p=horizontal?this[j,y]:this[y,j];
                    double w=weights[j-lo]*p.A;
                    a+=w;r+=p.R*w;g+=p.G*w;b+=p.B*w;
                }
                var pixel=a>0?new Rgba32(Byte(r/a),Byte(g/a),Byte(b/a),Byte(a/total)):default;
                if(horizontal) output[x,y]=pixel;else output[y,x]=pixel;
            }
        }
        return output;
    }
    public void Dispose()=>bytes=[];
}