using System;
using System.IO;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
namespace EchiZAP;

internal static class UpdateInstaller {
    static string Self=>Environment.ProcessPath??throw new IOException();
    static string Backup(string exe,string id)=>Path.Combine(Path.GetDirectoryName(exe)!,".echizap-"+id+".previous");

    static void CheckFile(string file){
        if(File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint))throw new InvalidDataException();
        for(var dir=new DirectoryInfo(Path.GetDirectoryName(file)!);dir!=null;dir=dir.Parent)
            if(dir.Attributes.HasFlag(FileAttributes.ReparsePoint))throw new InvalidDataException();
    }

    static string Hash(Stream f)=>Convert.ToHexString(SHA256.HashData(f));
    static string Hash(string path){using var f=File.OpenRead(path);return Hash(f);}
    internal static FileStream Verified(string file,ReleaseAsset release,bool checkVersion=true){
        CheckFile(file);
        var stream=File.OpenRead(file);
        try{
            // Windows can return the mapped process's old version resource for Self.
            // Inspect the staged image, then pin exactly those bytes by hash at launch.
            if(checkVersion){
                var info=FileVersionInfo.GetVersionInfo(file);
                if(info.ProductName!="EchiZAP"||info.OriginalFilename!="EchiZAP.dll"||
                    new Version(info.FileMajorPart,info.FileMinorPart,info.FileBuildPart)!=release.Version)
                    throw new InvalidDataException("Unexpected file version");
            }
            if((release.Size!=0&&stream.Length!=release.Size)||Hash(stream)!=release.Hash)throw new InvalidDataException("Unexpected hash");
            return stream;
        }catch{stream.Dispose();throw;}
    }

    internal static Task Install(ReleaseAsset release,IProgress<int> progress,CancellationToken cancel)=>Task.Run(async ()=>{
        string target=Self;
        CheckFile(target);
        if(!Path.GetExtension(target).Equals(".exe",StringComparison.OrdinalIgnoreCase)||
            FileVersionInfo.GetVersionInfo(target).ProductName!="EchiZAP")throw new InvalidDataException();
        string id=Guid.NewGuid().ToString("N");
        string backup=Backup(target,id),stage=backup+".part";
        try{
            await ReleaseFeed.Download(release,stage,progress,cancel);
            progress.Report(101);
            await Swap(target,stage,release,id,cancel);
        }finally{try{File.Delete(stage);}catch{}}
    },cancel);

    internal static async Task Swap(string target,string stage,ReleaseAsset release,string id,CancellationToken ct){
        if(release.Version<=ReleaseFeed.Current||release.Name!=ReleaseFeed.Name||!Guid.TryParseExact(id,"N",out _))throw new InvalidDataException();
        string backup=Backup(target,id);
        using(Verified(stage,release)){}
        string previous=Hash(target);
        ct.ThrowIfCancellationRequested();
        // Atomic on NTFS. Keep the mapped old image alive until the new UI signals readiness.
        File.Replace(stage,target,backup);
        try{
            using var locked=Verified(target,release,false);
            await UpdateHandoff.Prepare(target,release.Version,id+"."+previous,ct);
        }catch{
            // The mapped old image can be renamed, but ReplaceFile cannot open it for writing.
            if(Hash(backup)==previous)File.Move(backup,target,true);
            throw;
        }
    }

    // Never overwrite an unrelated file at a previous portable location.
    internal static bool SyncCopy(string source,string target,string oldHash){
        CheckFile(source);CheckFile(target);
        if(Hash(target)!=oldHash)return false;
        string stage=target+"."+Guid.NewGuid().ToString("N")+".part";
        try{
            File.Copy(source,stage);
            if(Hash(stage)!=Hash(source)||Hash(target)!=oldHash)throw new InvalidDataException();
            File.Replace(stage,target,null);
            return true;
        }finally{try{File.Delete(stage);}catch{}}
    }
    internal static async Task Cleanup(string ticket){
        var fields=ticket.Split('.');
        if(fields.Length!=2||!Guid.TryParseExact(fields[0],"N",out var id)||fields[1].Length!=64)return;
        string old=Backup(Self,id.ToString("N"));
        try{
            CheckFile(old);
            if(FileVersionInfo.GetVersionInfo(old).ProductName!="EchiZAP"||Hash(old)!=fields[1])return;
            for(int i=0;i<20;i++){
                await Task.Delay(500);
                try{File.Delete(old);return;}
                catch(IOException){}
                catch(UnauthorizedAccessException){}
            }
        }catch{}
    }
}
