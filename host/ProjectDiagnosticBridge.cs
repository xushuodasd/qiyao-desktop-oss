using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

namespace Qiyao
{
    internal sealed partial class NativeBridge
    {
        async Task<object> ReadProjectDiagnostics(Dictionary<string,object> args)
        {
            string chat=Field(args,"chat"),version=Field(args,"version"),root=Field(args,"expectedRoot");
            var input=local.ReadProjectDiagnosticInput(chat,version,root,Field(args,"path"));
            var result=await input.Analyze(Path.Combine(Path.GetDirectoryName(webDir),"automation"));
            RequireTaskScope(chat,"project.diagnostics","");
            local.DiagnosticProjectRoot(chat,version,root);
            return result;
        }
    }
}
