using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Qiyao
{
    internal sealed class McpLoopback : IDisposable
    {
        const string Path="/oauth/mcp/callback";
        readonly TcpListener listener=new TcpListener(IPAddress.Loopback,0);
        readonly string authority;
        internal readonly string State, Address;
        internal McpLoopback(string state){
            State=state;listener.Start(4);authority="127.0.0.1:"+((IPEndPoint)listener.LocalEndpoint).Port;
            Address="http://"+authority+Path;
        }
        public void Dispose(){listener.Stop();}

        async Task<string> Request(Stream stream,CancellationToken token){
            using(var request=new MemoryStream()){
                var buffer=new byte[1024];int size;
                while((size=await stream.ReadAsync(buffer,0,buffer.Length,token).ConfigureAwait(false))>0){
                    if(request.Length+size>8192)return "";
                    request.Write(buffer,0,size);
                    string http=Encoding.ASCII.GetString(request.GetBuffer(),0,(int)request.Length);
                    int end=http.IndexOf("\r\n\r\n",StringComparison.Ordinal);
                    if(end>=0)return http.Substring(0,end);
                }
            }
            return "";
        }
        Dictionary<string,string> Parse(string request){
            var lines=request.Split(new[]{"\r\n"},StringSplitOptions.None);
            if(lines.Length<2)return null;
            var head=lines[0].Split(' ');
            if(head.Length!=3||head[0]!="GET"||!(head[2]=="HTTP/1.1"||head[2]=="HTTP/1.0")||!head[1].StartsWith(Path+"?",StringComparison.Ordinal))return null;
            int hosts=0;
            for(int i=1;i<lines.Length;i++)if(lines[i].StartsWith("Host:",StringComparison.OrdinalIgnoreCase)){
                if(lines[i].Substring(5).Trim()!=authority)return null;
                hosts++;
            }
            if(hosts!=1)return null;
            var query=new Dictionary<string,string>(StringComparer.Ordinal);
            foreach(string item in head[1].Substring(Path.Length+1).Split('&')){
                int equals=item.IndexOf('=');if(equals<=0)return null;
                string name=Uri.UnescapeDataString(item.Substring(0,equals));
                if(query.ContainsKey(name))return null;
                query.Add(name,Uri.UnescapeDataString(item.Substring(equals+1).Replace('+',' ')));
            }
            string nonce;
            return query.TryGetValue("state",out nonce)&&nonce==State?query:null;
        }
        static async Task Reply(Stream stream,bool ok,CancellationToken token){
            string body=ok?"已收到授权响应，可以返回七曜。":"此请求与七曜当前授权不匹配。";
            byte[] bytes=Encoding.UTF8.GetBytes(body);
            byte[] head=Encoding.ASCII.GetBytes("HTTP/1.1 "+(ok?"200 OK":"400 Bad Request")+"\r\nContent-Type: text/plain; charset=utf-8\r\nContent-Length: "+bytes.Length+
                "\r\nCache-Control: no-store\r\nReferrer-Policy: no-referrer\r\nX-Content-Type-Options: nosniff\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(head,0,head.Length,token).ConfigureAwait(false);
            await stream.WriteAsync(bytes,0,bytes.Length,token).ConfigureAwait(false);
        }
        internal async Task<string> Wait(Uri issuer,CancellationToken token){
            using(token.Register(listener.Stop)){
                while(!token.IsCancellationRequested){
                    TcpClient client;
                    try{client=await listener.AcceptTcpClientAsync().ConfigureAwait(false);}
                    catch(SocketException){token.ThrowIfCancellationRequested();throw;}
                    catch(ObjectDisposedException){token.ThrowIfCancellationRequested();throw;}
                    using(client)
                    using(var timeout=CancellationTokenSource.CreateLinkedTokenSource(token)){
                        timeout.CancelAfter(TimeSpan.FromSeconds(3));
                        using(timeout.Token.Register(client.Close))try{
                            var stream=client.GetStream();
                            var values=Parse(await Request(stream,timeout.Token).ConfigureAwait(false));
                            string code="",iss;
                            bool valid=values!=null;
                            Uri callbackIssuer;
                            if(valid&&values.TryGetValue("iss",out iss))valid=Uri.TryCreate(iss,UriKind.Absolute,out callbackIssuer)&&callbackIssuer==issuer;
                            bool denied=valid&&values.ContainsKey("error");
                            bool complete=valid&&!denied&&values.TryGetValue("code",out code)&&code.Length>0&&code.Length<=4096;
                            try{await Reply(stream,denied||complete,timeout.Token).ConfigureAwait(false);}catch(IOException){}catch(ObjectDisposedException){}
                            if(denied)throw new InvalidOperationException("用户或授权服务拒绝了此次授权。");
                            if(complete){token.ThrowIfCancellationRequested();return code;}
                        }catch(IOException){token.ThrowIfCancellationRequested();}catch(ObjectDisposedException){token.ThrowIfCancellationRequested();}catch(OperationCanceledException){token.ThrowIfCancellationRequested();}
                    }
                }
            }
            throw new OperationCanceledException(token);
        }
    }
}
