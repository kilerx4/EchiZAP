using System;
using System.IO;
using System.Security.Cryptography;
namespace EchiZAP;
internal static class LocalStore{
    internal static byte[] Read(string file,byte[] purpose){
        if(new FileInfo(file).Length>262144)throw new IOException();
        byte[] data=File.ReadAllBytes(file);
#if MAC_APP
        return data;
#else
        return ProtectedData.Unprotect(data,purpose,DataProtectionScope.CurrentUser);
#endif
    }
    internal static void Write(string file,byte[] data,byte[] purpose,bool replace){
#if !MAC_APP
        data=ProtectedData.Protect(data,purpose,DataProtectionScope.CurrentUser);
#endif
        string temp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
        var options=new FileStreamOptions{Mode=FileMode.CreateNew,Access=FileAccess.Write,Share=FileShare.None};
        if(!OperatingSystem.IsWindows())options.UnixCreateMode=UnixFileMode.UserRead|UnixFileMode.UserWrite;
        try{
            using(var output=new FileStream(temp,options))output.Write(data);
            File.Move(temp,file,replace);
        }finally{if(File.Exists(temp))File.Delete(temp);}
    }
}
