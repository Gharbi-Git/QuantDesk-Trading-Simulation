using System.Diagnostics;
using System.Globalization;
using System.Text;
using QuantDesk.Modules.Simulation;

namespace QuantDesk.Api.Simulation;

// Operator-configured, local process. No client input reaches the executable path or command line.
public sealed class NativeSimulationMatcher(string executable) : ISimulationMatcher
{
    public bool Available => Path.IsPathFullyQualified(executable) && File.Exists(executable);
    public async Task<IReadOnlyList<SimNativeFill>> MatchAsync(IReadOnlyList<SimOrder> resting, SimOrder incoming, CancellationToken ct)
    {
        if(!Available) throw new IOException("Build and configure the local simulation bridge first.");
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct); timeout.CancelAfter(TimeSpan.FromSeconds(5));
        var token=timeout.Token;
        using var process=new Process { StartInfo=new ProcessStartInfo(executable) { UseShellExecute=false, CreateNoWindow=true,
            RedirectStandardInput=true, RedirectStandardOutput=true, RedirectStandardError=true } };
        try { if(!process.Start()) throw new IOException("Native matcher did not start."); }
        catch(System.ComponentModel.Win32Exception ex) { throw new IOException("Native matcher unavailable.",ex); }
        try
        {
            var output=process.StandardOutput.ReadToEndAsync(token); var errors=process.StandardError.ReadToEndAsync(token);
            var input=new StringBuilder().Append("QD_SIM_1 ").Append(resting.Count.ToString(CultureInfo.InvariantCulture)).Append('\n');
            foreach(var o in resting) Row(o,o.Open,"GTC");
            Row(incoming,incoming.Quantity,incoming.Policy=="ProtectedMarket"?"IOC":"GTC");
            void Row(SimOrder o,long qty,string tif) => input.Append(CultureInfo.InvariantCulture,$"{o.Id:N} {o.Owner:N} {(o.Side=="Buy"?"B":"S")} {checked((long)(o.Price*10000m))} {qty} {tif}\n");
            await process.StandardInput.WriteAsync(input.ToString().AsMemory(),token); process.StandardInput.Close();
            await process.WaitForExitAsync(token); var text=await output; _=await errors;
            if(process.ExitCode!=0 || text.Length>100_000) throw new IOException("Native matcher rejected the persisted book.");
            var lines=text.Split('\n',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
            if(lines.Length==1 && lines[0]=="SELF_TRADE") throw new InvalidOperationException("Order would execute against your own resting order. Cancel it first.");
            if(lines.Length==0) throw new IOException("Native response missing.");
            var header=lines[0].Split(' ',StringSplitOptions.RemoveEmptyEntries);
            if(header.Length!=2||header[0]!="OK"||!int.TryParse(header[1],NumberStyles.None,CultureInfo.InvariantCulture,out int count)||count!=lines.Length-1||count>resting.Count)
                throw new IOException("Invalid native response header.");
            var result=new List<SimNativeFill>();
            foreach(var line in lines.Skip(1))
            {
                var fields=line.Split(' ',StringSplitOptions.RemoveEmptyEntries);
                if(fields.Length!=3||!Guid.TryParseExact(fields[0],"N",out var id)||!long.TryParse(fields[1],NumberStyles.None,CultureInfo.InvariantCulture,out long qty)||
                    !long.TryParse(fields[2],NumberStyles.None,CultureInfo.InvariantCulture,out long price)) throw new IOException("Invalid native response row.");
                result.Add(new(id,qty,price/10000m));
            }
            return result;
        }
        catch(OperationCanceledException) when(!ct.IsCancellationRequested) { throw new IOException("Native matcher timed out; no session change committed."); }
        finally { if(!process.HasExited) { try { process.Kill(entireProcessTree:true); } catch(InvalidOperationException) { } } }
    }
}
