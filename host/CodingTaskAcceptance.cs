using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace Qiyao
{
    internal sealed class CodingTaskAcceptance
    {
        internal readonly string[] Documents, Checks;

        CodingTaskAcceptance(string[] documents, string[] checks)
        {
            Documents=documents; Checks=checks;
        }

        static string[] ReadList(Map args, string name)
        {
            object raw;
            if(!args.TryGetValue(name,out raw))return new string[0];
            var list=raw as IList;
            if(list==null)throw new IOException("已确认的验收条件格式无效。");
            if(list.Count>32)throw new IOException("同一工作树的必改文档或验收项超过 32 条，请分开核对后再交付。");
            var values=list.Cast<object>().Select(value=>value as string).ToArray();
            if(values.Any(value=>String.IsNullOrWhiteSpace(value)||value.Length>280||
                Regex.IsMatch(value,@"[\x00-\x1f\x7f\u202a-\u202e\u2066-\u2069]")))
                throw new IOException("已确认的验收条件格式无效。");
            return values;
        }

        internal static CodingTaskAcceptance Read(object value)
        {
            if(value==null)return new CodingTaskAcceptance(new string[0],new string[0]);
            var args=value as Map;
            if(args==null)throw new IOException("已确认的验收条件格式无效。");
            var paths=ReadList(args,"documents").Select(path=>path.Replace('\\','/')).ToArray();
            if(paths.Any(path=>!Regex.IsMatch(path,@"\.(?:md|mdx|rst|adoc|txt)\z",RegexOptions.IgnoreCase)||
                Regex.IsMatch(path,@"[:*?""<>|]")||path.Split('/').Any(part=>
                    part.Length==0||part=="."||part==".."||part.Equals(".git",StringComparison.OrdinalIgnoreCase)||
                    part.EndsWith(".",StringComparison.Ordinal)||part.EndsWith(" ",StringComparison.Ordinal))))
                throw new IOException("必改文档必须是任务目录中的相对文档路径。");
            return new CodingTaskAcceptance(paths.Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
                ReadList(args,"checks").Distinct(StringComparer.Ordinal).ToArray());
        }

        internal string ApprovalText()
        {
            string text="";
            if(Documents.Length>0)text+="\n\n必改文档\n"+String.Join("\n",Documents);
            if(Checks.Length>0)text+="\n\n请核对已确认的验收条件\n"+String.Join("\n",Checks);
            return text;
        }

        internal sealed class Missing : IOException
        {
            internal readonly string[] Documents;

            internal Missing(string[] documents, bool candidate) :
                base((candidate?"合入候选缺少已确认的文档更新：":"尚未更新确认必改的文档：")+String.Join("、",documents))
            {
                Documents=documents;
            }
        }
    }

    internal static partial class CodingTaskGit
    {
        internal static void RequireReviewedDocuments(string root, DeliveryReview review, CodingTaskAcceptance acceptance, CancellationToken stop)
        {
            if(acceptance==null||acceptance.Documents.Length==0)return;
            var missing=acceptance.Documents.Where(path=>{
                stop.ThrowIfCancellationRequested();
                return !review.Files.Contains(path,StringComparer.OrdinalIgnoreCase)||
                    LocalOperations.ReviewFileFingerprint(root,path)=="missing";
            }).ToArray();
            if(missing.Length>0)throw new CodingTaskAcceptance.Missing(missing,false);
        }

        static string DocumentBlob(string root, string commit, string path, CancellationToken stop)
        {
            var value=ReadGit(root,stop,"ls-tree","-z",commit,"--",path);
            int separator=value.IndexOf('\t');
            if(separator<0)return null;
            var fields=value.Substring(0,separator).Split(' ');
            return fields.Length==3&&(fields[0]=="100644"||fields[0]=="100755")&&fields[1]=="blob"?fields[2]:null;
        }

        static void RequireCandidateDocuments(string root, string baseline, string candidate, CodingTaskAcceptance acceptance, CancellationToken stop)
        {
            if(acceptance==null||acceptance.Documents.Length==0)return;
            var changed=ReadGit(root,stop,"diff","--name-only","-z","--no-renames","--no-ext-diff","--no-textconv",baseline,candidate)
                .Split(new[]{'\0'},StringSplitOptions.RemoveEmptyEntries);
            var missing=acceptance.Documents.Where(path=>{
                string actual=changed.SingleOrDefault(name=>String.Equals(name,path,StringComparison.OrdinalIgnoreCase));
                if(actual==null)return true;
                string result=DocumentBlob(root,candidate,actual,stop);
                return result==null||result==DocumentBlob(root,baseline,actual,stop);
            }).ToArray();
            if(missing.Length>0)throw new CodingTaskAcceptance.Missing(missing,true);
        }
    }
}
