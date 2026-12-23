using System;
using System.IO;
#if MAC_APP
using SkiaSharp;
#else
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
#endif

namespace EchiZAP;

// Store a small re-encoded crop only. The original, EXIF data and source path
// never become part of preferences, diagnostics or the updater.
internal sealed record AvatarPhoto(byte[] Png,int Width,int Height){
    internal const int Size=384;
    const int MaxBytes=25*1024*1024;
    internal static string FileName(string home)=>Path.Combine(home,"avatar.png");
    internal static AvatarPhoto? Saved(string home){
        try{
            using var stream=File.OpenRead(FileName(home));
            if(stream.Length>1024*1024)return null;
            return Read(stream,true);
        }catch{return null;}
    }
    internal static void Save(string home,AvatarPhoto? photo){
        var path=FileName(home);
        if(photo==null){File.Delete(path);return;}
        if(photo.Width!=Size||photo.Height!=Size)throw new InvalidDataException();
        Directory.CreateDirectory(home);
        string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        var options=new FileStreamOptions{Mode=FileMode.CreateNew,Access=FileAccess.Write,Share=FileShare.None};
        if(!OperatingSystem.IsWindows())options.UnixCreateMode=UnixFileMode.UserRead|UnixFileMode.UserWrite;
        try{
            using(var output=new FileStream(temp,options))output.Write(photo.Png);
            File.Move(temp,path,true);
        }finally{if(File.Exists(temp))File.Delete(temp);}
    }
    internal static AvatarPhoto Read(Stream stream,bool saved=false){
        if(stream.Length is <24 or >MaxBytes)throw new InvalidDataException();
        var data=new byte[(int)stream.Length];
        stream.ReadExactly(data);
        bool png=data.AsSpan(0,8).SequenceEqual(new byte[]{137,80,78,71,13,10,26,10});
        if(!png&&(saved||data[0]!=255||data[1]!=216||data[2]!=255))throw new InvalidDataException();
        if(png){
            int w=System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(16));
            int h=System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(20));
            CheckSize(w,h,saved);
        }
        return ConvertPhoto(data,saved,null);
    }
    internal AvatarPhoto Crop(AvatarFrame frame)=>ConvertPhoto(Png,false,frame);

    static void CheckSize(int w,int h,bool saved){
        if(w<=0||h<=0||w>16384||h>16384||(long)w*h>40000000||
            (saved&&(w!=Size||h!=Size)))throw new InvalidDataException();
    }
    static AvatarPhoto ConvertPhoto(byte[] data,bool saved,AvatarFrame? crop){
        using var buffer=new MemoryStream(data,false);
#if MAC_APP
        using var codec=SKCodec.Create(buffer)??throw new InvalidDataException();
        int w=codec.Info.Width,h=codec.Info.Height;
#else
        using var image=Image.FromStream(buffer,false,false);
        int w=image.Width,h=image.Height;
#endif
        CheckSize(w,h,saved);
#if MAC_APP
        int orientation=(int)codec.EncodedOrigin;
#else
        int orientation=1;
        if(image.PropertyIdList.AsSpan().Contains(0x112)&&image.GetPropertyItem(0x112)?.Value is {Length:>=2} exif)
            orientation=BitConverter.ToUInt16(exif,0);
#endif
        bool swap=orientation is >=5 and <=8;
        int width=swap?h:w,height=swap?w:h;
        double scale=Math.Min(1,2048.0/Math.Max(width,height));
        int dw=crop==null?Math.Max(1,(int)Math.Round(width*scale)):Size;
        int dh=crop==null?Math.Max(1,(int)Math.Round(height*scale)):Size;
        int x=crop?.X??0,y=crop?.Y??0;
        int sw=crop?.Side??width,sh=crop?.Side??height;
        using var output=new MemoryStream();
#if MAC_APP
        using var source=new SKBitmap(new SKImageInfo(w,h,SKColorType.Bgra8888,SKAlphaType.Premul));
        if(codec.GetPixels(source.Info,source.GetPixels())!=SKCodecResult.Success)throw new InvalidDataException();
        using var dest=new SKBitmap(dw,dh);
        using(var canvas=new SKCanvas(dest)){
            canvas.Clear(SKColors.Transparent);
            using var paint=new SKPaint{FilterQuality=SKFilterQuality.High};
            canvas.Scale((float)dw/sw,(float)dh/sh);
            canvas.Translate(-x,-y);
            canvas.Translate(width/2f,height/2f);
            if(orientation is 2 or 4 or 5 or 7)canvas.Scale(-1,1);
            canvas.RotateDegrees(orientation switch{3 or 4=>180,5 or 6=>90,7 or 8=>-90,_=>0});
            canvas.DrawBitmap(source,-w/2f,-h/2f,paint);
        }
        using var encoded=dest.Encode(SKEncodedImageFormat.Png,100);
        encoded.SaveTo(output);
#else
        if(orientation is >=2 and <=8)image.RotateFlip(orientation switch{
            2=>RotateFlipType.RotateNoneFlipX,3=>RotateFlipType.Rotate180FlipNone,4=>RotateFlipType.RotateNoneFlipY,
            5=>RotateFlipType.Rotate90FlipX,6=>RotateFlipType.Rotate90FlipNone,7=>RotateFlipType.Rotate270FlipX,
            _=>RotateFlipType.Rotate270FlipNone});
        using var dest=new Bitmap(dw,dh,PixelFormat.Format32bppPArgb);
        using(var g=Graphics.FromImage(dest)){
            g.InterpolationMode=InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode=PixelOffsetMode.HighQuality;
            using var attributes=new ImageAttributes();
            attributes.SetWrapMode(WrapMode.TileFlipXY);
            g.DrawImage(image,new Rectangle(0,0,dw,dh),x,y,sw,sh,GraphicsUnit.Pixel,attributes);
        }
        dest.Save(output,ImageFormat.Png);
#endif
        return new(output.ToArray(),dw,dh);
    }
}

internal sealed class AvatarFrame(AvatarPhoto photo){
    double cx=photo.Width/2.0,cy=photo.Height/2.0;
    internal int Side{get;private set;}=Math.Min(photo.Width,photo.Height);
    internal int X=>Math.Clamp((int)Math.Round(cx-Side/2.0),0,photo.Width-Side);
    internal int Y=>Math.Clamp((int)Math.Round(cy-Side/2.0),0,photo.Height-Side);
    internal void Update(double zoom,double dx=0,double dy=0){
        Side=Math.Max(1,(int)Math.Round(Math.Min(photo.Width,photo.Height)/Math.Clamp(zoom,1,4)));
        cx=Math.Clamp(cx-dx*Side,Side/2.0,photo.Width-Side/2.0);
        cy=Math.Clamp(cy-dy*Side,Side/2.0,photo.Height-Side/2.0);
    }
}
