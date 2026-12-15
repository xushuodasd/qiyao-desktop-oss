using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace Qiyao
{
    public sealed partial class NetworkServices
    {
        static string FeedText(string input,int limit)
        {
            var text=Regex.Replace(WebUtility.HtmlDecode(Regex.Replace(input??"", "<[^>]{0,1000}>"," ")),@"\s+"," ").Trim();
            return text.Length>limit?text.Substring(0,limit):text;
        }
        internal static List<object> ReadFeed(string xml,DateTimeOffset since)
        {
            var doc=new XmlDocument{XmlResolver=null};
            using(var reader=XmlReader.Create(new StringReader(xml),new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=4000000}))
                doc.Load(reader);
            var items=new List<object>();
            foreach(XmlNode item in doc.SelectNodes("/rss/channel/item")){
                string title=FeedText(item["title"]==null?"":item["title"].InnerText,200);
                Uri uri;
                if(title==""||item["link"]==null||!Uri.TryCreate(item["link"].InnerText.Trim(),UriKind.Absolute,out uri)||
                    (uri.Scheme!="https"&&uri.Scheme!="http")||uri.UserInfo!="")continue;
                DateTimeOffset published=DateTimeOffset.MinValue;
                bool dated=item["pubDate"]!=null&&DateTimeOffset.TryParse(item["pubDate"].InnerText,CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal,out published);
                string date=item["pubDate"]==null?"":item["pubDate"].InnerText;
                if(since!=DateTimeOffset.MinValue&&(!dated||published<since||published>DateTimeOffset.UtcNow.AddMinutes(10)))continue;
                items.Add(Obj("title",title,"url",uri.AbsoluteUri,"date",dated?date:"",
                    "snippet",FeedText(item["description"]==null?"":item["description"].InnerText,380)));
                if(items.Count>=6)break;
            }
            return items;
        }
        async Task<object> LiveSearch(Map args,CancellationToken ct)
        {
            string query=Required(Str(args,"query"),"检索词",200).Trim(),kind=Str(args,"kind");
            if(kind!="web"&&kind!="news"&&kind!="today")throw Error("不支持该检索类型。");
            var q=Uri.EscapeDataString(query);
            var china=Uri.EscapeDataString(query+" when:1d");
            string[] urls=kind=="web"?new[]{"https://cn.bing.com/search?format=rss&q="+q,"https://www.bing.com/search?format=rss&q="+q}:
                new[]{"https://www.bing.com/news/search?format=rss&q="+q,
                    "https://news.google.com/rss/search?hl=zh-CN&gl=CN&ceid=CN:zh-Hans&q="+(kind=="today"?china:q)};
            var since=kind=="today"?new DateTimeOffset(DateTime.Today):DateTimeOffset.MinValue;
            bool read=false;
            foreach(string url in urls){
                try{
                    using(var req=new HttpRequestMessage(HttpMethod.Get,url)){
                        req.Headers.UserAgent.ParseAdd("Mozilla/5.0 (compatible; QiyaoDesktop/0.15)");
                        using(var res=await http.SendAsync(req,HttpCompletionOption.ResponseHeadersRead,ct).ConfigureAwait(false)){
                            if(!res.IsSuccessStatusCode)continue;
                            var items=ReadFeed(await Body(res,ct).ConfigureAwait(false),since);read=true;
                            if(items.Count>0)return Obj("searchedAt",DateTimeOffset.Now.ToString("o"),"results",items);
                        }
                    }
                }catch(XmlException){}catch(HttpRequestException){}
            }
            if(!read)throw Error("搜索服务暂时无法访问，请稍后重试。");
            return Obj("searchedAt",DateTimeOffset.Now.ToString("o"),"results",new object[0]);
        }
    }
}
