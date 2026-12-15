using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using System.Xml;
using System.Xml.Linq;

namespace Qiyao
{
    internal sealed class WorkbookFile : IDisposable
    {
        internal const long MaxSize = 40L * 1024 * 1024;
        static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
        static readonly Regex CellAddress = new Regex(@"\A\$?([A-Za-z]{1,3})\$?([1-9][0-9]{0,6})\z", RegexOptions.CultureInvariant);
        static readonly Regex FormatLiterals = new Regex(@"""[^""]*""|\\.|_.|\*.");
        static readonly Regex SheetPart = new Regex(@"\Axl/worksheets/[\w.-]+\.xml\z", RegexOptions.CultureInvariant);
        struct Position
        {
            internal int Row, Column;
            internal string Address {
                get {
                    int n=Column;
                    string letters="";
                    while(n>0){n--;letters=(char)('A'+n%26)+letters;n/=26;}
                    return letters+Row.ToString(Invariant);
                }
            }
        }
        sealed class Sheet
        {
            internal string Name, Path, State;
        }
        sealed class Edit
        {
            internal Position Cell;
            internal string Type, Value;
        }
        readonly ZipArchive archive;
        readonly List<Sheet> sheets = new List<Sheet>();
        readonly bool date1904;
        string[] strings;
        int[] formats;
        Dictionary<int,string> custom;

        internal WorkbookFile(Stream input, ZipArchiveMode mode=ZipArchiveMode.Read)
        {
            if(input.Length>MaxSize)throw new IOException("工作簿超过 40 MB。");
            archive=new ZipArchive(input,mode,true);
            try{
                if(archive.Entries.Count>6000)throw new InvalidDataException("工作簿的内部项目过多。");
                var book=PreviewFile.Part(archive,"xl/workbook.xml").Root;
                var links=PreviewFile.Part(archive,"xl/_rels/workbook.xml.rels").Root;
                var bookProperties=Child(book,"workbookPr");
                string basis=Attr(bookProperties,"date1904");
                date1904=basis=="1"||basis=="true";
                foreach(var node in Children(Child(book,"sheets"),"sheet")){
                    string id=node.Attributes().Where(a=>a.Name.LocalName=="id"&&a.Name.Namespace!=XNamespace.None).Select(a=>a.Value).FirstOrDefault();
                    var link=Children(links,"Relationship").FirstOrDefault(e=>id!=null&&Attr(e,"Id")==id&&Attr(e,"TargetMode")!="External"&&Attr(e,"Type").EndsWith("/worksheet",StringComparison.Ordinal));
                    if(link==null)continue;
                    string target=Attr(link,"Target");
                    string path=target.StartsWith("/",StringComparison.Ordinal)?target.TrimStart('/') : "xl/"+target;
                    if(SheetPart.IsMatch(path))sheets.Add(new Sheet{Name=Attr(node,"name"),Path=path,State=Attr(node,"state")});
                }
            }catch{archive.Dispose();throw;}
        }

        public void Dispose(){archive.Dispose();}
        static IEnumerable<XElement> Children(XElement parent,string name){return parent==null?Enumerable.Empty<XElement>():parent.Elements().Where(e=>e.Name.LocalName==name);}
        static XElement Child(XElement parent,string name){return Children(parent,name).FirstOrDefault();}
        static string Attr(XElement node,string name){return node==null?"":(string)node.Attribute(name)??"";}
        static string RichText(XElement node){return String.Concat(Children(node,"t").Concat(Children(node,"r").SelectMany(run=>Children(run,"t"))).Select(e=>e.Value));}
        static int Integer(string text,int fallback=-1){int n;return Int32.TryParse(text,NumberStyles.None,Invariant,out n)?n:fallback;}

        internal static string Revision(Stream input)
        {
            if(input.Length>MaxSize)throw new IOException("工作簿超过 40 MB。");
            input.Position=0;
            using(var hash=SHA256.Create()){
                string revision=BitConverter.ToString(hash.ComputeHash(input)).Replace("-","").ToLowerInvariant();
                input.Position=0;
                return revision;
            }
        }

        internal object Describe(string path,string revision)
        {
            return new {path,revision,sheets=sheets.Select(s=>new {name=s.Name,state=s.State.Length==0?"visible":s.State}).ToArray()};
        }

        Sheet Select(string name)
        {
            var sheet=sheets.FirstOrDefault(s=>String.Equals(s.Name,name,StringComparison.OrdinalIgnoreCase));
            if(sheet==null)throw new InvalidDataException("找不到工作表「"+name+"」。请先列出工作表。");
            return sheet;
        }

        static bool TryPosition(string text,out Position position)
        {
            position=new Position();var match=CellAddress.Match(text??"");
            if(!match.Success)return false;
            foreach(char letter in match.Groups[1].Value.ToUpperInvariant())position.Column=position.Column*26+(letter-'A'+1);
            position.Row=Integer(match.Groups[2].Value);
            return position.Column<=16384&&position.Row<=1048576;
        }

        List<Edit> Changes(string input)
        {
            if(input.Length>14000)throw new InvalidDataException("此次 Excel 修改内容过长，请缩小范围。");
            Dictionary<string,string>[] data;
            try{data=new JavaScriptSerializer{MaxJsonLength=14000,RecursionLimit=12}.Deserialize<Dictionary<string,string>[]>(input);}
            catch(ArgumentException){throw new InvalidDataException("修改内容必须是带 address、type 和 value 的 JSON 数组。");}
            catch(InvalidOperationException){throw new InvalidDataException("修改内容必须是带 address、type 和 value 的 JSON 数组。");}
            if(data==null||data.Length==0||data.Length>40)throw new InvalidDataException("每次需指定 1–40 个单元格。");
            var result=new List<Edit>();var used=new HashSet<string>();
            foreach(var item in data){
                string address,type,value;Position cell;
                if(item==null||!item.TryGetValue("address",out address)||!TryPosition(address,out cell)||!used.Add(cell.Address)||!item.TryGetValue("type",out type))
                    throw new InvalidDataException("每个单元格必须有唯一有效的地址和类型。");
                if(!item.TryGetValue("value",out value))value="";
                value=value??"";
                if(type=="text"){
                    if(value.Length>2000)throw new InvalidDataException("单个单元格的写入文本超过 2,000 字符。");
                    try{XmlConvert.VerifyXmlChars(value);}catch(XmlException){throw new InvalidDataException("单元格文本包含不支持的字符。");}
                }else if(type=="number"){
                    double number;
                    if(!Double.TryParse(value,NumberStyles.Float,Invariant,out number)||Double.IsInfinity(number)||Double.IsNaN(number))throw new InvalidDataException("单元格需要有效的数字。");
                    value=number.ToString("R",Invariant);
                }else if(type=="boolean"){
                    bool flag;if(!Boolean.TryParse(value,out flag))throw new InvalidDataException("布尔值请填写 true 或 false。");
                    value=flag?"1":"0";
                }else if(type=="date"){
                    DateTime date;
                    if(!DateTime.TryParseExact(value,"yyyy-MM-dd",Invariant,DateTimeStyles.None,out date))throw new InvalidDataException("日期请用 YYYY-MM-DD 格式。");
                }else if(type!="blank")throw new InvalidDataException("单元格类型支持 text、number、boolean、date 或 blank。");
                result.Add(new Edit{Cell=cell,Type=type,Value=value});
            }
            return result;
        }

        static int Compare(Position left,Position right){int row=left.Row.CompareTo(right.Row);return row!=0?row:left.Column.CompareTo(right.Column);}

        static XElement NumberedElement(IEnumerable<XElement> siblings,string key,int desired,Func<string,int> number,Func<XElement> create,XElement parent,bool insert)
        {
            int index=0;
            foreach(var current in siblings){
                int n=number(Attr(current,key));index=n>0?n:index+1;
                if(index==desired)return current;
                if(index>desired){if(!insert)return null;var item=create();current.AddBeforeSelf(item);return item;}
            }
            if(!insert)return null;
            var element=create();var last=siblings.LastOrDefault();
            if(last==null)parent.AddFirst(element);else last.AddAfterSelf(element);
            return element;
        }

        static XElement SheetCell(XElement root,Position cell,bool insert)
        {
            var data=Child(root,"sheetData");
            if(data==null)throw new InvalidDataException("工作表缺少有效的单元格数据。");
            var ns=data.Name.Namespace;
            var row=NumberedElement(Children(data,"row"),"r",cell.Row,s=>Integer(s),()=>new XElement(ns+"row",new XAttribute("r",cell.Row)),data,insert);
            if(row==null)return null;
            return NumberedElement(Children(row,"c"),"r",cell.Column,s=>{Position p;return TryPosition(s,out p)?p.Column:-1;},
                ()=>new XElement(ns+"c",new XAttribute("r",cell.Address)),row,insert);
        }

        static bool Contains(XElement element,Position cell,bool skipStart)
        {
            var range=Attr(element,"ref").Split(':');Position start,end;
            if(range.Length!=2||!TryPosition(range[0],out start)||!TryPosition(range[1],out end))return false;
            return (!skipStart||Compare(cell,start)!=0)&&cell.Row>=start.Row&&cell.Row<=end.Row&&cell.Column>=start.Column&&cell.Column<=end.Column;
        }

        internal string EditCells(string name,string input,bool apply)
        {
            var edits=Changes(input);var sheet=Select(name);var document=PreviewFile.Part(archive,sheet.Path);
            var root=document.Root;
            var formulas=root.Descendants().Where(e=>e.Name.LocalName=="f"&&Attr(e,"ref").Length>0).ToArray();
            var merges=Children(Child(root,"mergeCells"),"mergeCell").ToArray();
            var review=new List<string>();
            var json=new JavaScriptSerializer();
            foreach(var edit in edits){
                string address=edit.Cell.Address;var existing=SheetCell(root,edit.Cell,false);
                if(Child(existing,"f")!=null||formulas.Any(f=>Contains(f,edit.Cell,false)))throw new InvalidDataException(address+" 位于公式区域，暂时只能修改普通单元格。");
                if(merges.Any(f=>Contains(f,edit.Cell,true)))throw new InvalidDataException(address+" 是合并区域的一部分，请选择左上角单元格。");
                if(apply)WriteCell(root,existing,edit);
                else{
                    int budget=24000;object oldValue;
                    DescribeCell(address,existing,ref budget,out oldValue);
                    string before=oldValue==null?"（空）":json.Serialize(oldValue);
                    string next=edit.Type=="blank"?"（清空）":edit.Type=="boolean"?(edit.Value=="1"?"true":"false"):edit.Type=="text"?json.Serialize(edit.Value):edit.Value;
                    review.Add(address+"\n原值 "+before+"\n新值 "+next);
                }
            }
            if(apply){
                // The optional dimension can become stale when a formerly empty cell is created.
                var dimension=Child(root,"dimension");if(dimension!=null)dimension.Remove();
                archive.GetEntry(sheet.Path).Delete();
                using(var stream=archive.CreateEntry(sheet.Path,CompressionLevel.Optimal).Open())document.Save(stream,SaveOptions.DisableFormatting);
            }
            string label=edits.Count==1?edits[0].Cell.Address:String.Join("、",edits.Select(e=>e.Cell.Address));
            return "工作表「"+sheet.Name+"」 · "+label+"\n\n"+String.Join("\n\n",review);
        }

        static void WriteCell(XElement root,XElement existing,Edit edit)
        {
            if(existing==null&&edit.Type=="blank")return;
            var cell=existing??SheetCell(root,edit.Cell,true);
            var value=Child(cell,"v");if(value!=null)value.Remove();
            var inline=Child(cell,"is");if(inline!=null)inline.Remove();
            var ns=cell.Name.Namespace;
            string type=edit.Type=="text"?"inlineStr":edit.Type=="boolean"?"b":edit.Type=="date"?"d":null;
            cell.SetAttributeValue("t",type);
            if(edit.Type=="text")cell.AddFirst(new XElement(ns+"is",new XElement(ns+"t",new XAttribute(XNamespace.Xml+"space","preserve"),edit.Value)));
            else if(edit.Type!="blank")cell.AddFirst(new XElement(ns+"v",edit.Value));
        }

        internal object Read(string path,string name,string range,string revision)
        {
            var sheet=Select(name);
            var bounds=range.Trim().Split(':');Position first,last;
            if(bounds.Length>2||!TryPosition(bounds[0],out first)||!TryPosition(bounds[bounds.Length-1],out last)||last.Row<first.Row||last.Column<first.Column)
                throw new InvalidDataException("请输入有效的单元格区域，例如 B2:D20。");
            int width=last.Column-first.Column+1,height=last.Row-first.Row+1;
            if((long)width*height>200)throw new InvalidDataException("每次最多读取 200 个单元格，请缩小区域。");
            var root=PreviewFile.Part(archive,sheet.Path).Root;
            var found=new Dictionary<string,XElement>();
            int rowNumber=0;
            foreach(var row in Children(Child(root,"sheetData"),"row")){
                rowNumber=Integer(Attr(row,"r"),rowNumber+1);
                if(rowNumber<first.Row||rowNumber>last.Row)continue;
                int column=0;
                foreach(var cell in Children(row,"c")){
                    Position p;
                    if(!TryPosition(Attr(cell,"r"),out p))p=new Position{Row=rowNumber,Column=column+1};
                    column=p.Column;
                    if(p.Row==rowNumber&&column>=first.Column&&column<=last.Column)found[p.Address]=cell;
                }
            }
            var cells=new List<object>();int budget=24000;
            for(int r=first.Row;r<=last.Row;r++)for(int c=first.Column;c<=last.Column;c++){
                string address=new Position{Row=r,Column=c}.Address;XElement cell;
                object ignored;found.TryGetValue(address,out cell);cells.Add(DescribeCell(address,cell,ref budget,out ignored));
            }
            return new {path,sheet=sheet.Name,range=first.Address+":"+last.Address,revision,cells};
        }

        object DescribeCell(string address,XElement cell,ref int budget,out object display)
        {
            string type=Attr(cell,"t");
            var valueNode=Child(cell,"v");
            var formula=Child(cell,"f");
            string raw=valueNode==null?null:valueNode.Value;
            object value=raw;string valueType=raw==null?"blank":"text";
            bool truncated=false;
            switch(type){
                case "inlineStr": value=RichText(Child(cell,"is"));valueType="text";break;
                case "s":
                    if(strings==null){var table=PreviewFile.Part(archive,"xl/sharedStrings.xml",false);strings=Children(table==null?null:table.Root,"si").Select(RichText).ToArray();}
                    int no=Integer(raw);
                    if(no<0||no>=strings.Length)throw new InvalidDataException("工作簿中的共享文本索引无效。");
                    value=strings[no];valueType="text";break;
                case "d": valueType=raw==null?"blank":"date";break;
                case "b": if(raw!=null){value=raw=="1";valueType="boolean";}break;
                case "e": valueType="error";break;
                case "": case "n":
                    double number;
                    if(Double.TryParse(raw,NumberStyles.Float,Invariant,out number)&&!Double.IsInfinity(number)&&!Double.IsNaN(number)){
                        valueType="number";value=number;
                        string dateType=DateType(Integer(Attr(cell,"s"),0));
                        if(dateType!=null){string date=DateValue(number,dateType);if(date!=null){valueType=dateType;value=date;}}
                    }
                    break;
            }
            if(value is string)value=Clip((string)value,ref budget,ref truncated);
            display=value;
            if(formula==null)return new {address,type=valueType,value,truncated};
            return new {address,type="formula",formula=Clip(formula.Value,ref budget,ref truncated),formulaKind=Attr(formula,"t"),
                sharedIndex=Attr(formula,"si"),cachedType=valueType,cachedValue=value,truncated};
        }

        static string Clip(string value,ref int budget,ref bool truncated)
        {
            int count=Math.Min(value.Length,Math.Min(2000,budget));budget-=count;
            if(count==value.Length)return value;
            truncated=true;return value.Substring(0,count);
        }

        string DateType(int style)
        {
            if(formats==null){
                var part=PreviewFile.Part(archive,"xl/styles.xml",false);var root=part==null?null:part.Root;
                formats=Children(Child(root,"cellXfs"),"xf").Select(e=>Integer(Attr(e,"numFmtId"),0)).ToArray();
                custom=new Dictionary<int,string>();
                foreach(var node in Children(Child(root,"numFmts"),"numFmt"))custom[Integer(Attr(node,"numFmtId"))]=Attr(node,"formatCode");
            }
            int id=style>=0&&style<formats.Length?formats[style]:0;
            if((id>=14&&id<=17)||(id>=27&&id<=36)||(id>=50&&id<=58))return "date";
            if((id>=18&&id<=21)||(id>=45&&id<=47))return "time";
            if(id==22)return "datetime";
            string format;
            if(!custom.TryGetValue(id,out format))return null;
            string code=Regex.Replace(FormatLiterals.Replace(format,""),@"\[(?![hms]+\])[^\]]*\]","",RegexOptions.IgnoreCase);
            bool date=Regex.IsMatch(code,@"[yd]|m{3,}",RegexOptions.IgnoreCase),time=Regex.IsMatch(code,@"[hs]|am/pm",RegexOptions.IgnoreCase);
            if(date&&time)return "datetime";
            return date?"date":time?"time":null;
        }

        string DateValue(double serial,string type)
        {
            try{
                if(type=="time")return TimeSpan.FromDays(serial).ToString("c",Invariant);
                if(!date1904&&serial>=60&&serial<61)return type=="date"?"1900-02-29":"1900-02-29T"+DateTime.MinValue.AddDays(serial-60).ToString("HH:mm:ss",Invariant);
                DateTime date=(date1904?new DateTime(1904,1,1):new DateTime(1899,12,31)).AddDays(!date1904&&serial>=61?serial-1:serial);
                return date.ToString(type=="date"?"yyyy-MM-dd":"yyyy-MM-dd'T'HH:mm:ss",Invariant);
            }catch(ArgumentException){return null;}
        }
    }
}
