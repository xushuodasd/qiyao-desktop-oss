using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace Qiyao
{
    // curl connects to the validated address while TLS verifies the original hostname.
    internal static class WorkflowHttp
    {
        internal static bool PublicV4(IPAddress ip){
            if(ip.AddressFamily!=AddressFamily.InterNetwork)return false;
            var b=ip.GetAddressBytes();
            return !(b[0]==0||b[0]==10||b[0]==127||b[0]>=224||
                (b[0]==100&&b[1]>=64&&b[1]<=127)||(b[0]==169&&b[1]==254)||
                (b[0]==172&&b[1]>=16&&b[1]<=31)||(b[0]==192&&(b[1]==168||(b[1]==0&&(b[2]==0||b[2]==2))||(b[1]==88&&b[2]==99)))||
                (b[0]==198&&(b[1]==18||b[1]==19||(b[1]==51&&b[2]==100)))||(b[0]==203&&b[1]==0&&b[2]==113));
        }
        internal static Uri Endpoint(string value){
            Uri uri;
            if(value==null||value.Length>4096||!Uri.TryCreate(value,UriKind.Absolute,out uri)||uri.Scheme!="https"||
                uri.Port!=443||uri.UserInfo.Length>0||uri.Fragment.Length>0||uri.HostNameType!=UriHostNameType.Dns||
                !uri.IdnHost.Contains(".")||uri.IdnHost.EndsWith(".localhost",StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("请输入公网域名的 HTTPS 地址。");
            return uri;
        }
        static string Quote(string s){
            if(s.IndexOf('\0')>=0)throw new InvalidDataException("请求内容包含无效字符。");
            return "\""+s.Replace("\\","\\\\").Replace("\"","\\\"").Replace("\r","\\r").Replace("\n","\\n").Replace("\t","\\t")+"\"";
        }
        internal static async Task<object> Send(Uri uri,string method,Map headers,string body,int seconds,CancellationToken token){
            var allowed=new HashSet<string>(StringComparer.OrdinalIgnoreCase){"Accept","Accept-Language","Content-Type","X-Request-Id"};
            if(!new[]{"GET","HEAD","POST","PUT","PATCH","DELETE"}.Contains(method))throw new InvalidDataException("不支持此 HTTP 方法。");
            if(body.Length>128000)throw new InvalidDataException("请求正文超过 128,000 字符。");
            var resolved=await Dns.GetHostAddressesAsync(uri.IdnHost).ConfigureAwait(false);
            var ip=resolved.FirstOrDefault(PublicV4);
            if(ip==null)throw new InvalidDataException("域名没有可访问的公网 IPv4 地址。");
            token.ThrowIfCancellationRequested();
            var cfg=new StringBuilder();
            cfg.AppendLine("url = "+Quote(uri.AbsoluteUri));
            cfg.AppendLine("resolve = "+Quote(uri.IdnHost+":443:"+ip));
            cfg.AppendLine("max-time = "+Math.Max(1,Math.Min(60,seconds)).ToString(CultureInfo.InvariantCulture));
            if(method=="HEAD")cfg.AppendLine("head");
            else cfg.AppendLine("request = "+Quote(method));
            if(headers!=null)foreach(var pair in headers){
                var val=pair.Value as string;
                if(!allowed.Contains(pair.Key)||val==null||val.Length>2000||val.Any(char.IsControl))throw new InvalidDataException("请求头不受支持或含有无效字符。");
                cfg.AppendLine("header = "+Quote(pair.Key+": "+val));
            }
            if(body.Length>0){
                if(method=="GET"||method=="HEAD")throw new InvalidDataException("此方法不能带请求正文。");
                cfg.AppendLine("data-raw = "+Quote(body));
            }
            var exe=Path.Combine(Environment.SystemDirectory,"curl.exe");
            if(!File.Exists(exe))throw new InvalidOperationException("当前 Windows 缺少系统 curl.exe。");
            var info=new ProcessStartInfo(exe,"-q --silent --show-error --include --ipv4 --globoff --proto =https --noproxy * --max-filesize 524288 --http1.1 --config -"){
                UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,RedirectStandardInput=true
            };
            // Ignore ambient curl/TLS settings; do not forward saved application credentials.
            foreach(string key in new[]{"CURL_CA_BUNDLE","SSL_CERT_FILE","SSL_CERT_DIR","SSLKEYLOGFILE"})info.EnvironmentVariables.Remove(key);
            using(var proc=Process.Start(info))
            using(token.Register(()=>Kill(proc))){
                try{
                    var error=proc.StandardError.ReadToEndAsync();
                    var packet=ReadLimited(proc.StandardOutput.BaseStream,proc,token);
                    byte[] config=new UTF8Encoding(false).GetBytes(cfg.ToString());
                    using(var input=proc.StandardInput.BaseStream){await input.WriteAsync(config,0,config.Length,token).ConfigureAwait(false);}
                    var response=await packet.ConfigureAwait(false);
                    await error.ConfigureAwait(false);proc.WaitForExit();token.ThrowIfCancellationRequested();
                    if(proc.ExitCode!=0)throw new IOException("HTTPS 请求失败（curl "+proc.ExitCode+"）。请检查网址、证书、响应大小和超时设置。");
                    return Parse(response);
                }finally{Kill(proc);}
            }
        }
        static void Kill(Process p){try{if(!p.HasExited)p.Kill();}catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}}
        static async Task<byte[]> ReadLimited(Stream input,Process process,CancellationToken ct){
            using(var mem=new MemoryStream()){
                var block=new byte[8192];int n;
                while((n=await input.ReadAsync(block,0,block.Length,ct).ConfigureAwait(false))>0){
                    if(mem.Length+n>560000){Kill(process);throw new IOException("HTTP 响应超过大小限制。");}
                    mem.Write(block,0,n);
                }
                return mem.ToArray();
            }
        }
        internal static object Parse(byte[] bytes){
            string response=new UTF8Encoding(false,true).GetString(bytes);
            int at=0;
            while(at<response.Length){
                int end=response.IndexOf("\r\n\r\n",at,StringComparison.Ordinal);
                if(end<0||end-at>32768)break;
                var lines=response.Substring(at,end-at).Split(new[]{"\r\n"},StringSplitOptions.None);
                var fields=lines[0].Split(' ');int status;
                if(fields.Length<2||!fields[0].StartsWith("HTTP/")||!int.TryParse(fields[1],out status))break;
                at=end+4;
                if(status>=100&&status<200)continue;
                var headers=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
                foreach(string line in lines.Skip(1)){
                    int colon=line.IndexOf(':');if(colon<=0)continue;
                    string key=line.Substring(0,colon).ToLowerInvariant();
                    if(new[]{"content-type","date","etag","last-modified","content-length","retry-after","cache-control"}.Contains(key))headers[key]=line.Substring(colon+1).Trim();
                }
                return new {status,headers,body=response.Substring(at)};
            }
            throw new IOException("未能读取 HTTP 响应头。");
        }
    }
}
