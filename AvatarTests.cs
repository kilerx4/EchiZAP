using System;
using System.IO;
using System.Linq;
namespace EchiZAP;

internal static class AvatarTests{
    internal static void Run(Stream input,Action<bool,string> check){
        string home=Directory.CreateTempSubdirectory("EchiZAP-picture-").FullName;
        try{
            var path=AvatarPhoto.FileName(home);
            check(AvatarPhoto.Saved(home)==null,"avatar default");
            using var jpeg=new MemoryStream();
#if MAC_APP
            using(var bitmap=new SkiaSharp.SKBitmap(160,80)){
                bitmap.Erase(SkiaSharp.SKColors.Purple);
                using var encoded=bitmap.Encode(SkiaSharp.SKEncodedImageFormat.Jpeg,90);
                encoded.SaveTo(jpeg);
            }
#else
            using(var bitmap=new System.Drawing.Bitmap(160,80))
                bitmap.Save(jpeg,System.Drawing.Imaging.ImageFormat.Jpeg);
#endif
            jpeg.Position=0;
            var wide=AvatarPhoto.Read(jpeg);
            var landscape=new AvatarFrame(wide);
            check(wide.Width==160&&wide.Height==80&&landscape.X==40&&landscape.Y==0&&landscape.Side==80,
                "avatar JPEG landscape square");
            var source=AvatarPhoto.Read(input);
            var view=new AvatarFrame(source);
            check(view.Side==source.Width&&view.X==0&&view.Y>0,"avatar portrait centered");
            view.Update(2,2,-2);
            check(view.X==0&&view.Y+view.Side==source.Height,"avatar bottom left clamp");
            var lower=source.Crop(view);
            view.Update(2,-5,5);
            var upper=source.Crop(view);
            check(view.Y==0&&view.X+view.Side==source.Width&&!lower.Png.SequenceEqual(upper.Png),"avatar pan changes crop");
            AvatarPhoto.Save(home,upper);
            var restored=AvatarPhoto.Saved(home);
            check(restored is {Width:384,Height:384}&&File.ReadAllBytes(path).SequenceEqual(upper.Png),"avatar persistent square PNG");
            var modified=File.GetLastWriteTimeUtc(path);
            check(AvatarPhoto.Saved(home)!=null&&File.GetLastWriteTimeUtc(path)==modified&&File.ReadAllBytes(path).SequenceEqual(upper.Png),
                "avatar reopening preserves crop bytes and modification time");
            foreach(var bad in new[]{new byte[24],upper.Png[..24],new byte[]{0xff,0xd8,0xff}}){
                try{AvatarPhoto.Read(new MemoryStream(bad));throw new Exception("avatar input accepted");}
                catch(Exception e)when(e is InvalidDataException or ArgumentException or System.Runtime.InteropServices.ExternalException){}
            }
            using(var large=new MemoryStream()){
                large.SetLength(25*1024*1024+1);
                try{AvatarPhoto.Read(large);throw new Exception("avatar file limit");}catch(InvalidDataException){}
            }
            check(File.ReadAllBytes(path).SequenceEqual(upper.Png),"avatar bad inputs preserve selection");
            AvatarPhoto.Save(home,lower);
            check(Directory.GetFiles(home).Length==1&&File.ReadAllBytes(path).SequenceEqual(lower.Png),"avatar atomic replacement");
            File.WriteAllText(path,"corrupt");
            check(AvatarPhoto.Saved(home)==null,"avatar broken file fallback");
            AvatarPhoto.Save(home,null);
            check(!File.Exists(path),"avatar restore original");
        }finally{Directory.Delete(home,true);}
    }
}
