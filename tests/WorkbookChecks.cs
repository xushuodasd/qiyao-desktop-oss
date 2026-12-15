using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Qiyao;
using Map=System.Collections.Generic.Dictionary<string,object>;

internal static class WorkbookChecks
{
    const string Xml="http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    static readonly JavaScriptSerializer Json=new JavaScriptSerializer();
    static void Check(bool condition,string message){if(!condition)throw new Exception(message);}
    static void Blocked(Action action){
        try{action();}catch(IOException){return;}catch(InvalidDataException){return;}catch(OperationCanceledException){return;}
        throw new Exception("Expected a blocked operation");
    }
    static Map MapOf(object value){return Json.Deserialize<Map>(Json.Serialize(value));}
    static void Part(ZipArchive zip,string name,string body){using(var writer=new StreamWriter(zip.CreateEntry(name).Open(),new UTF8Encoding(false)))writer.Write(body);}
    static void MakeBook(string path){
        using(var file=File.Create(path))using(var zip=new ZipArchive(file,ZipArchiveMode.Create)){
            Part(zip,"[Content_Types].xml","<Types xmlns='http://schemas.openxmlformats.org/package/2006/content-types'><Default Extension='rels' ContentType='application/vnd.openxmlformats-package.relationships+xml'/><Default Extension='xml' ContentType='application/xml'/><Override PartName='/xl/workbook.xml' ContentType='application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml'/><Override PartName='/xl/worksheets/sheet1.xml' ContentType='application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml'/><Override PartName='/xl/worksheets/sheet2.xml' ContentType='application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml'/></Types>");
            const string relations="http://schemas.openxmlformats.org/officeDocument/2006/relationships";
            Part(zip,"_rels/.rels","<Relationships xmlns='http://schemas.openxmlformats.org/package/2006/relationships'><Relationship Id='rId1' Type='"+relations+"/officeDocument' Target='xl/workbook.xml'/></Relationships>");
            Part(zip,"xl/workbook.xml","<workbook xmlns='"+Xml+"' xmlns:r='"+relations+"'><sheets><sheet name='项目' sheetId='1' r:id='rId1'/><sheet name='核对' sheetId='2' r:id='rId2' state='hidden'/></sheets></workbook>");
            Part(zip,"xl/_rels/workbook.xml.rels","<Relationships xmlns='http://schemas.openxmlformats.org/package/2006/relationships'><Relationship Id='rId1' Type='"+relations+"/worksheet' Target='worksheets/sheet1.xml'/><Relationship Id='rId2' Type='"+relations+"/worksheet' Target='/xl/worksheets/sheet2.xml'/></Relationships>");
            Part(zip,"xl/styles.xml","<styleSheet xmlns='"+Xml+"'><cellXfs count='2'><xf numFmtId='0'/><xf numFmtId='14'/></cellXfs></styleSheet>");
            Part(zip,"xl/sharedStrings.xml","<sst xmlns='"+Xml+"'><si><r><t>事</t></r><r><t>项</t></r><rPh><t>phonetic note</t></rPh></si></sst>");
            Part(zip,"xl/worksheets/sheet1.xml","<worksheet xmlns='"+Xml+"'><sheetData><row r='2'><c r='B2' t='s'><v>0</v></c><c r='C2' s='1'><v>45658</v></c><c r='D2'><f>B3+2</f><v>17</v></c><c r='E2' t='b'><v>1</v></c></row><row r='3'><c r='B3'><v>15</v></c><c r='D3'><f>B3+3</f></c></row></sheetData></worksheet>");
            Part(zip,"xl/worksheets/sheet2.xml","<worksheet xmlns='"+Xml+"'><sheetData><row r='1'><c r='A1' t='inlineStr'><is><t>隐表</t></is></c></row></sheetData></worksheet>");
        }
    }
    static int Main(string[] args){
        try{Run(args[0]);return 0;}catch(Exception error){Console.Error.WriteLine(error);return 1;}
    }
    static void Run(string area){
        string data=Directory.CreateDirectory(Path.Combine(area,"data")).FullName;
        string outside=Directory.CreateDirectory(Path.Combine(area,"outside")).FullName;
        string path=Path.Combine(outside,"example.xlsx");MakeBook(path);
        var local=new LocalOperations(data,Path.Combine(area,"app"));
        Func<string,string> version=chat=>(string)MapOf(local.Status(chat))["version"];
        Func<string,string,string,string,string,Map> read=(chat,operation,file,sheet,range)=>MapOf(local.Run(chat,version(chat),operation,new Map{{"path",file},{"sheet",sheet},{"range",range}},(a,b)=>false));
        Blocked(()=>read("chat","workbookList",path,"",""));
        string reference=(string)MapOf(local.AttachWorkbook("chat",path))["reference"];
        Check(Path.GetExtension(local.WorkbookPreviewName("chat",reference))==".xlsx","Preview has real extension");
        var book=read("chat","workbookList",reference,"","");
        var sheets=(IList)book["sheets"];
        Check(sheets.Count==2&&(string)((Map)sheets[1])["state"]=="hidden","Enumerates both worksheets and visibility");
        var rangeResult=read("chat","workbookRead",reference,"项目","$b$2:E3");
        var cells=(IList)rangeResult["cells"];
        Check((string)((Map)cells[0])["address"]=="B2"&&(string)((Map)cells[0])["value"]=="事项","Range and rich shared text");
        Check((string)((Map)cells[1])["type"]=="date"&&(string)((Map)cells[1])["value"]=="2025-01-01","Date style decoded");
        Check((string)((Map)cells[2])["formula"]=="B3+2"&&Convert.ToInt32(((Map)cells[2])["cachedValue"])==17,"Formula metadata and cached value");
        Check((bool)((Map)cells[3])["value"]&&(string)((Map)cells[5])["type"]=="blank","Boolean and genuinely blank cells");
        Check(((Map)cells[6])["cachedValue"]==null,"Missing cache is distinguished from zero");
        Check(Equals(book["revision"],rangeResult["revision"]),"Read receipts agree on source revision");
        Check(Json.Serialize(read("chat","workbookRead",reference,"核对","A1")).Contains("隐表"),"Reads second sheet by name");
        Blocked(()=>read("chat","workbookRead",reference,"没有","B2"));
        Blocked(()=>read("chat","workbookRead",reference,"项目","A1:XFD1"));
        Blocked(()=>read("other","workbookList",reference,"",""));
        string neighbor=Path.Combine(outside,"neighbor.xlsx");MakeBook(neighbor);
        Blocked(()=>read("chat","workbookList",neighbor,"",""));
        using(var input=(FileStream)local.Run("chat",version("chat"),"panelPreview",new Map{{"path",reference}},(a,b)=>false))
            Check(Json.Serialize(PreviewFile.Read("example.xlsx",input).Describe("fixture")).Contains("xlsx"),"Selected workbooks share right-panel preview");
        VerifyEdits(local,version("chat"),reference,path,(string)book["revision"]);
        string currentRevision=(string)read("chat","workbookList",reference,"","")["revision"];
        VerifyRevocation(local,version("chat"),reference,currentRevision);
        Blocked(()=>read("chat","workbookList",reference,"",""));
        Console.WriteLine("PASS: Excel attachment, range read, approval, safe copy, overwrite, concurrent replacement, stale revision, concurrent revocation and preview");
    }

    static string ReadPart(string path,string part){
        using(var file=File.OpenRead(path))using(var zip=new ZipArchive(file,ZipArchiveMode.Read))
        using(var reader=new StreamReader(zip.GetEntry(part).Open()))return reader.ReadToEnd();
    }

    static void VerifyRevocation(LocalOperations local,string version,string reference,string revision){
        var update=new Map{{"path",reference},{"sheet","项目"},{"revision",revision},{"destination","revoked.xlsx"},
            {"changes","[{\"address\":\"B3\",\"type\":\"number\",\"value\":\"99\"}]"}};
        using(var entered=new ManualResetEventSlim())
        using(var proceed=new ManualResetEventSlim()){
            var worker=Task.Run(()=>local.Run("chat",version,"workbookApply",update,(title,description)=>{
                entered.Set();
                if(!proceed.Wait(TimeSpan.FromSeconds(5)))throw new TimeoutException("Workbook test could not resume its worker.");
                return true;
            }));
            Check(entered.Wait(TimeSpan.FromSeconds(5)),"Workbook worker reaches confirmation");
            local.ReleaseWorkbook("chat",reference);
            proceed.Set();
            Blocked(()=>worker.GetAwaiter().GetResult());
        }
        Check(!File.Exists(Path.Combine(local.CurrentFolder("chat"),"revoked.xlsx")),"Revocation prevents publication by a worker with an earlier grant");
    }

    static void VerifyEdits(LocalOperations local,string version,string reference,string path,string revision){
        const string changes="[{\"address\":\"C2\",\"type\":\"number\",\"value\":\"45659\"},{\"address\":\"A1\",\"type\":\"text\",\"value\":\"=SUM(1,2)\"}]";
        var update=new Map{{"path",reference},{"sheet","项目"},{"revision",revision},{"destination","revised.xlsx"},{"changes",changes}};
        byte[] original=File.ReadAllBytes(path);
        string copy=Path.Combine(local.CurrentFolder("chat"),"revised.xlsx");
        var review=(LocalOperations.WorkbookReview)local.Run("chat",version,"workbookPlan",update,(a,b)=>false);
        Check(review.Body.Contains("C2")&&review.Body.Contains("2025-01-01")&&review.Body.Contains("45659")&&review.Body.Contains(copy),"Review shows cells, original values, proposed values and actual file");
        Blocked(()=>local.Run("chat",version,"workbookApply",update,(a,b)=>false));
        Check(!File.Exists(copy)&&original.SequenceEqual(File.ReadAllBytes(path)),"Cancellation leaves both paths unchanged");
        Map receipt=MapOf(local.Run("chat",version,"workbookApply",update,(a,b)=>true));
        Check((string)receipt["path"]==copy&&File.Exists(copy)&&original.SequenceEqual(File.ReadAllBytes(path)),"Save a copy preserves the original");
        foreach(string part in new[]{"xl/worksheets/sheet2.xml","xl/styles.xml","xl/workbook.xml","xl/sharedStrings.xml"})
            Check(ReadPart(copy,part)==ReadPart(path,part),"Unaffected preserved part: "+part);
        var read=(IList)MapOf(local.Run("chat",version,"workbookRead",new Map{{"path",copy},{"sheet","项目"},{"range","A1:D2"}},(a,b)=>false))["cells"];
        Check((string)((Map)read[0])["type"]=="text"&&(string)((Map)read[0])["value"]=="=SUM(1,2)","Formula-looking text stays literal");
        Check((string)((Map)read[6])["value"]=="2025-01-02"&&(string)((Map)read[7])["formula"]=="B3+2","Existing date style and unrelated formula preserved");
        Blocked(()=>local.Run("chat",version,"workbookApply",update,(a,b)=>true));
        update["destination"]=Path.Combine(Path.GetDirectoryName(path),"unapproved.xlsx");
        Blocked(()=>local.Run("chat",version,"workbookPlan",update,(a,b)=>true));
        update["destination"]="overwrite";
        update["changes"]="[{\"address\":\"D2\",\"type\":\"number\",\"value\":\"16\"}]";
        Blocked(()=>local.Run("chat",version,"workbookPlan",update,(a,b)=>true));
        update["changes"]=changes;
        local.Run("chat",version,"workbookPlan",update,(a,b)=>true);
        using(var held=new FileStream(path,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
            Blocked(()=>local.Run("chat",version,"workbookApply",update,(a,b)=>true));
        int writes=0;
        local.Run("chat",version,"workbookApply",update,(a,b)=>true,()=>writes++);
        Blocked(()=>local.Run("chat",version,"workbookApply",update,(a,b)=>true,()=>writes++));
        Check(writes==1&&!original.SequenceEqual(File.ReadAllBytes(path)),"Overwrite works once and stale revisions prevent replays");
        string directory=Path.GetDirectoryName(path);
        Check(!Directory.GetFiles(directory,".qiyao-recovery-*.xlsx").Any(),"Successful overwrite cleans its verified backup");
        File.WriteAllBytes(path,original);
        string concurrentSave=Path.Combine(directory,"concurrent-save.xlsx");
        File.WriteAllBytes(concurrentSave,original);
        using(var file=File.Open(concurrentSave,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
        using(var workbook=new WorkbookFile(file,ZipArchiveMode.Update))
            workbook.EditCells("项目","[{\"address\":\"B3\",\"type\":\"number\",\"value\":\"617\"}]",true);
        byte[] concurrentContents=File.ReadAllBytes(concurrentSave);
        Check(!original.SequenceEqual(concurrentContents),"Concurrent revision must differ from the approved revision");
        bool sawConflict=false;
        try{
            local.Run("chat",version,"workbookApply",update,(a,b)=>true,()=>File.Replace(concurrentSave,path,null));
        }catch(IOException error){
            string saved=Directory.GetFiles(directory,".qiyao-recovery-*.xlsx").Single();
            Check(error.Message.Contains(saved)&&File.ReadAllBytes(saved).SequenceEqual(concurrentContents),"Concurrent revision is recoverable and named in the conflict");
            Check(ReadPart(path,"xl/worksheets/sheet1.xml")==ReadPart(copy,"xl/worksheets/sheet1.xml"),"The reviewed Excel edit remains available separately from the concurrent revision");
            sawConflict=true;
        }
        Check(sawConflict,"Replacement after revision validation must report a conflict");
    }
}
