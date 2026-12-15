using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Qiyao
{
    internal sealed class PreviewFile
    {
        readonly string name,kind,media;
        readonly object body;
        internal readonly byte[] Bytes;
        internal string Media { get { return media; } }
        internal string Name { get { return name; } }
        internal string OfficeFormat { get; private set; }
        internal string OfficeLabel { get { return OfficeFormat=="docx"?"Word":"PowerPoint"; } }
        internal bool IsHtml { get { return media!=null&&media.StartsWith("text/html",StringComparison.Ordinal); } }
        internal static string ImagePath(string encodedPath){
            var parts=encodedPath.Split('/');
            if(parts.Length>16)return null;
            for(int i=0;i<parts.Length;i++){
                string part=Uri.UnescapeDataString(parts[i]);
                if(part.Length==0||part=="."||part==".."||part.EndsWith(".")||part.EndsWith(" ")||
                   part.IndexOfAny(Path.GetInvalidFileNameChars())>=0||part.Contains("%"))return null;
                parts[i]=part;
            }
            string ext=Path.GetExtension(parts[parts.Length-1]);
            return Regex.IsMatch(ext,@"\A\.(jpe?g|png|gif|webp|bmp|ico)\z",RegexOptions.IgnoreCase)?Path.Combine(parts):null;
        }
        internal object Describe(string id){return new {name,kind,body,id,officeFormat=OfficeFormat};}
        PreviewFile(string name,string kind,object body=null,byte[] bytes=null,string media=null){
            this.name=name;this.kind=kind;this.body=body;Bytes=bytes;this.media=media;
        }

        static readonly Dictionary<string,string> native=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase){
            {".pdf","application/pdf"},{".html","text/html; charset=utf-8"},{".htm","text/html; charset=utf-8"},
            {".png","image/png"},{".jpg","image/jpeg"},{".jpeg","image/jpeg"},{".gif","image/gif"},{".webp","image/webp"},
            {".bmp","image/bmp"},{".ico","image/x-icon"},
            {".mp4","video/mp4"},{".webm","video/webm"},{".mp3","audio/mpeg"},{".wav","audio/wav"},{".ogg","audio/ogg"}
        };
        internal static PreviewFile Read(string filename,Stream input,bool richOffice=false){
            string name=Path.GetFileName(filename),ext=Path.GetExtension(name).ToLowerInvariant(),media;
            if(native.TryGetValue(ext,out media)){
                long max=ext==".html"||ext==".htm"?2L*1024*1024:40L*1024*1024;
                if(input.Length>max)throw new IOException("文件过大，无法在侧栏预览。");
                using(var bytes=new MemoryStream()){
                    var buffer=new byte[32768];int n;
                    while((n=input.Read(buffer,0,buffer.Length))>0){
                        if(bytes.Length+n>max)throw new IOException("文件过大，无法在侧栏预览。");
                        bytes.Write(buffer,0,n);
                    }
                    return new PreviewFile(name,"native",null,bytes.ToArray(),media);
                }
            }
            if(ext==".docx"||ext==".xlsx"||ext==".pptx"){
                if(input.Length>40L*1024*1024)throw new IOException("Office 文件超过 40 MB，无法在侧栏预览。");
                using(var zip=new ZipArchive(input,ZipArchiveMode.Read,true)){
                    if(zip.Entries.Count>6000)throw new IOException("Office 文件的内部项目过多。");
                    if(!richOffice||ext==".xlsx")return new PreviewFile(name,ext.Substring(1),ext==".docx"?Word(zip):ext==".xlsx"?Workbook(zip):Slides(zip));
                    if(zip.GetEntry(ext==".docx"?"word/document.xml":"ppt/presentation.xml")==null)
                        throw new InvalidDataException("缺少有效的 Office 内容。");
                    if(zip.Entries.Any(entry=>entry.Length>24L*1024*1024)||zip.Entries.Sum(entry=>entry.Length)>96L*1024*1024)
                        throw new InvalidDataException("Office 文件解压后的内容过大。");
                }
                input.Position=0;
                using(var bytes=new MemoryStream()){
                    input.CopyTo(bytes);
                    return new PreviewFile(name,"native",null,bytes.ToArray()){OfficeFormat=ext.Substring(1)};
                }
            }
            if(!LocalOperations.TextFile(name)&&!Regex.IsMatch(ext,@"^\.(markdown|svg|rtf|conf|env|tex|sql|properties|diff|patch|dockerfile)$"))
                return new PreviewFile(name,"unsupported");
            using(var reader=new StreamReader(input,new UTF8Encoding(false,true),true,4096,true)){
                var chars=new char[200001];int length=reader.ReadBlock(chars,0,chars.Length);
                return new PreviewFile(name,ext==".md"||ext==".markdown"?"markdown":ext==".csv"||ext==".tsv"?"table":"text",
                    new {text=new String(chars,0,Math.Min(200000,length)),truncated=length==chars.Length,separator=ext==".tsv"?"\t":","});
            }
        }

        internal static XDocument Part(ZipArchive zip,string path,bool required=true){
            var entry=zip.GetEntry(path);
            if(entry==null){if(required)throw new InvalidDataException("文件缺少有效的 Office 内容。");return null;}
            if(entry.Length>8*1024*1024)throw new InvalidDataException("Office 文件中的单个预览内容过大。");
            using(var stream=entry.Open())
            using(var xml=XmlReader.Create(stream,new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=8000000}))
                return XDocument.Load(xml);
        }
        static string Clip(string value,int limit){return value.Length>limit?value.Substring(0,limit):value;}
        static string Text(XElement value){return Clip(String.Concat(value.Descendants().Where(e=>e.Name.LocalName=="t").Select(e=>e.Value)),1400);}
        static IEnumerable<XElement> Children(XElement parent,string name){return parent.Elements().Where(e=>e.Name.LocalName==name);}
        static string Attr(XElement e,string name){return e.Attributes().Where(a=>a.Name.LocalName==name).Select(a=>a.Value).FirstOrDefault()??"";}

        static object Word(ZipArchive zip){
            var root=Part(zip,"word/document.xml").Root;
            var body=Children(root,"body").First();
            var blocks=new List<object>();int remaining=180000;
            foreach(var el in body.Elements().Take(240)){
                if(remaining<=0)break;
                if(el.Name.LocalName=="p"){
                    string value=Text(el);remaining-=value.Length;
                    string style=el.Descendants().Where(x=>x.Name.LocalName=="pStyle").Select(x=>Attr(x,"val")).FirstOrDefault()??"";
                    if(value.Length>0)blocks.Add(new {kind="paragraph",text=value,heading=style.StartsWith("Heading",StringComparison.OrdinalIgnoreCase)||style=="Title"});
                }else if(el.Name.LocalName=="tbl"){
                    var rows=new List<string[]>();
                    foreach(var row in Children(el,"tr").Take(60)){
                        var cells=Children(row,"tc").Take(16).Select(cell=>Clip(Text(cell),250)).ToArray();
                        remaining-=cells.Sum(x=>x.Length);rows.Add(cells);if(remaining<=0)break;
                    }
                    blocks.Add(new {kind="table",rows});
                }
            }
            return new {blocks};
        }

        static object Workbook(ZipArchive zip){
            var book=Part(zip,"xl/workbook.xml");
            var links=Part(zip,"xl/_rels/workbook.xml.rels");
            var shared=Part(zip,"xl/sharedStrings.xml",false);
            var strings=shared==null?new string[0]:Children(shared.Root,"si").Take(24000).Select(x=>Clip(Text(x),250)).ToArray();
            var sheets=new List<object>();
            foreach(var sheet in book.Descendants().Where(x=>x.Name.LocalName=="sheet").Take(6)){
                string id=Attr(sheet,"id");
                var link=links.Root.Elements().FirstOrDefault(x=>Attr(x,"Id")==id&&Attr(x,"TargetMode")!="External");
                if(link==null)continue;
                string target=Attr(link,"Target");
                string path=target.StartsWith("/")?target.TrimStart('/'):"xl/"+target;
                if(!Regex.IsMatch(path,@"\Axl/worksheets/[\w.-]+\.xml\z"))continue;
                var rows=new List<string[]>();
                foreach(var row in Part(zip,path).Descendants().Where(x=>x.Name.LocalName=="row").Take(100)){
                    var cells=new string[30];int fallback=0,used=0;
                    foreach(var cell in Children(row,"c").Take(120)){
                        string address=Attr(cell,"r");int col=0;
                        foreach(char c in address.TakeWhile(c=>c>='A'&&c<='Z').Take(3))col=col*26+(c-'A'+1);
                        int index=col==0?fallback:col-1;fallback=index+1;
                        if(index>=cells.Length)continue;
                        string value=Children(cell,"v").Select(x=>x.Value).FirstOrDefault()??"";
                        string type=Attr(cell,"t");int no;
                        if(type=="s")value=Int32.TryParse(value,out no)&&no>=0&&no<strings.Length?strings[no]:"";
                        else if(type=="inlineStr")value=Text(cell);
                        cells[index]=Clip(value,180);used=Math.Max(used,index+1);
                    }
                    rows.Add(cells.Take(used).ToArray());
                }
                sheets.Add(new {name=Clip(Attr(sheet,"name"),120),rows});
            }
            return new {sheets};
        }

        static object Slides(ZipArchive zip){
            var slides=new List<object>();
            var presentation=Part(zip,"ppt/presentation.xml");
            var links=Part(zip,"ppt/_rels/presentation.xml.rels");
            foreach(var item in presentation.Descendants().Where(e=>e.Name.LocalName=="sldId").Take(24)){
                string id=item.Attributes().Where(a=>a.Name.LocalName=="id"&&a.Name.Namespace!=XNamespace.None).Select(a=>a.Value).FirstOrDefault();
                var link=links.Root.Elements().FirstOrDefault(x=>Attr(x,"Id")==id&&Attr(x,"TargetMode")!="External");
                if(link==null)continue;
                string target=Attr(link,"Target"),path=target.StartsWith("/")?target.TrimStart('/'):"ppt/"+target;
                if(!Regex.IsMatch(path,@"\Appt/slides/slide[0-9]{1,6}\.xml\z"))continue;
                string[] lines=Part(zip,path).Descendants().Where(x=>x.Name.LocalName=="p").Take(40).Select(x=>Clip(Text(x),350)).Where(x=>x.Length>0).ToArray();
                slides.Add(new {lines});
            }
            if(slides.Count==0)throw new InvalidDataException("没有可预览的幻灯片。");
            return new {slides};
        }
    }
}
