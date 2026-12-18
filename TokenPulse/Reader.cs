using System.IO;
using System.Text.Json;
using System.Globalization;

namespace TokenPulse;

internal record Session(string Id, string Project, bool IsAgent)
{
    public string Label => (IsAgent ? "子任务 · " : "") + (Project == "" ? "会话" : Project);
    public string Code => Id.Length > 6 ? Id[^6..] : Id;
    public string Name => Label + "  ·  " + Code;
}
internal record Measure(long At, Session Source, string Model, long Output, long Input, long Cached, long Thinking,
                       long? Ms, long? First = null)
{
    public double? Rate => Ms > 0 ? Output * 1000.0 / Ms : null;
    public static double? Mean(IEnumerable<Measure> rows)
    {
        long tokens=0, elapsed=0;
        foreach (var x in rows)
            if (x.Ms is > 0) { tokens+=x.Output; elapsed+=x.Ms.Value; }
        return elapsed>0 ? tokens*1000.0/elapsed : null;
    }
}
internal record Reading(long Clock, List<Measure> Requests, List<Measure> Turns, List<string> Warnings);

internal sealed class LogReader
{
    readonly string root;
    public LogReader(string? folder=null) {
        var env = Environment.GetEnvironmentVariable("CODEX_HOME");
        root = folder ?? (!string.IsNullOrWhiteSpace(env) ? env : Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".codex"));
        root = Path.GetFullPath(root);
    }
    readonly Dictionary<string,Journal> journals = new();
    readonly Dictionary<string,SortedSet<(long At,bool Done)>> markers = new();
    long last;
    public Reading Read()
    {
        long now=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), min=now-3600000;
        var snap=new Reading(now, new(), new(), new());
        if (!Directory.Exists(root)) { snap.Warnings.Add("未找到 Codex 数据目录"); return snap; }
        if (now<last) { last=0; journals.Clear(); markers.Clear(); }
        try
        {
            // Small overlap handles late commits without counting duplicate events.
            foreach(var x in LocalDb.Events(root, Math.Max(min-300000,last-15000)))
            {
                if(!markers.TryGetValue(x.Id,out var set)) markers[x.Id]=set=new();
                set.Add((x.At,x.Done));
            }
            last=now;
        }
        catch (Exception) { snap.Warnings.Add("生成计时暂不可用"); }
        foreach(var pair in markers.ToArray()) {
            pair.Value.RemoveWhere(x=>x.At<min-300000);
            if(pair.Value.Count==0) markers.Remove(pair.Key);
        }
        List<(string Id, string Path, string Model, bool Agent, string Project)> files;
        try { files=LocalDb.Sessions(root, min-30000); }
        catch (Exception) {
            snap.Warnings.Add("会话索引暂不可用");
            files=new();
        }
        int bad=0;
        string basePath = Normalize(Path.Combine(root,"sessions")).TrimEnd('\\')+"\\";
        foreach(var (id,file,model,agent,project) in files) {
            try {
                if (!Guid.TryParse(id,out _) || string.IsNullOrWhiteSpace(file)) continue;
                string path=Normalize(file);
                if(!path.StartsWith(basePath,StringComparison.OrdinalIgnoreCase) ||
                   !path.EndsWith(id+".jsonl",StringComparison.OrdinalIgnoreCase)) continue;
                if(!journals.TryGetValue(id,out var j) || path!=j.FileName)
                    journals[id]=j=new Journal(path,new Session(id, project,agent));
                j.Poll(min,model);
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {bad++;}
        }
        if(bad>0) snap.Warnings.Add($"{bad} 个会话读取受限");
        foreach (var (id,journal) in journals.ToArray()) {
            journal.Append(snap, min, markers.GetValueOrDefault(id));
            if(journal.LastVisit<min-60000) journals.Remove(id);
        }
        snap.Requests.Sort((a,b)=>b.At.CompareTo(a.At));
        snap.Turns.Sort((a,b)=>b.At.CompareTo(a.At));
        return snap;
    }
    static string Normalize(string p) => Path.GetFullPath(p.StartsWith(@"\\?\") ? p[4..] : p);

    internal sealed class Journal
    {
        public string FileName {get;}
        readonly Session source;
        public long LastVisit {get; private set;}
        long offset, boundary;
        readonly List<(Measure Row, long After,string Key)> req=new();
        readonly List<Measure> turns=new();
        readonly Dictionary<string,Measure> pending=new();
        readonly HashSet<string> keys=new();
        public Journal(string path, Session session) {FileName=path;source=session;}

        static JsonElement Prop(JsonElement obj,string key) => obj.ValueKind==JsonValueKind.Object &&
            obj.TryGetProperty(key,out var p) ? p:default;
        static long Num(JsonElement obj,string key) => Prop(obj,key) is {ValueKind: JsonValueKind.Number} n &&
            n.TryGetInt64(out long result) ? result : 0;
        static string Str(JsonElement obj,string key) => Prop(obj,key) is {ValueKind: JsonValueKind.String} s ?
            s.GetString()??"" : "";
        static long Stamp(ReadOnlySpan<byte> line) {
            if(!line.StartsWith("{\"timestamp\":\""u8)) return 0;
            int end=line[14..].IndexOf((byte)'"');
            if (end is <= 0 or > 64) return 0;
            Span<char> stamp = stackalloc char[64];
            int length = System.Text.Encoding.UTF8.GetChars(line.Slice(14,end), stamp);
            return DateTimeOffset.TryParse(stamp[..length],CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal,out var t) ? t.ToUnixTimeMilliseconds():0;
        }
        // Search backwards in chunks. Even a very old but still active thread can be hundreds of MB.
        static long SeekRecent(FileStream fs,long end,long min,byte[] buffer) {
            long cursor=end;
            while(cursor>buffer.Length) {
                long from=cursor-buffer.Length;
                fs.Position=from; fs.ReadExactly(buffer);
                var span=buffer.AsSpan();
                int i=span.IndexOf((byte)'\n');
                while (i>=0 && i+70<span.Length) {
                    long first=Stamp(span[(i+1)..]);
                    if(first>0) { if(first<min) return from+i+1; break; }
                    var next=span[(i+1)..].IndexOf((byte)'\n');
                    i=next<0?-1:i+1+next;
                }
                cursor=from;
            }
            return 0;
        }
        // Keep the position at the last newline. A partial write will be retried on the next refresh.
        public void Poll(long min,string model) {
            LastVisit=min+3600000;
            using var f=new FileStream(FileName,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
            long end=f.Length;
            if(end==offset) return;
            if(end<offset) {offset=boundary=0;req.Clear();keys.Clear();pending.Clear();turns.Clear();}
            byte[] block=System.Buffers.ArrayPool<byte>.Shared.Rent(131072);
            byte[] line=System.Buffers.ArrayPool<byte>.Shared.Rent(131072);
            try {
                if(offset==0) offset=SeekRecent(f,end,min-300000,block);
                f.Position=offset;
                int used=0;
                while(f.Position<end) {
                    int len=f.Read(block,0,(int)Math.Min(end-f.Position,block.Length));
                    if(len==0) break;
                    int i=0;
                    while(i<len) {
                        int n=Array.IndexOf(block,(byte)'\n',i,len-i);
                        int count=(n<0?len:n)-i;
                        if(used+count<=line.Length) Buffer.BlockCopy(block,i,line,used,count);
                        used=Math.Min(line.Length+1,used+count);
                        if(n<0)break;
                        offset=f.Position-len+n+1;
                        if(used<=line.Length && used>0) {
                            try { Parse(line.AsMemory(0,used),min-300000,model); }
                            catch(JsonException) { /* A damaged line must not stop later records. */ }
                        }
                        used=0; i=n+1;
                    }
                }
            } finally {
                System.Buffers.ArrayPool<byte>.Shared.Return(block,true);
                System.Buffers.ArrayPool<byte>.Shared.Return(line,true);
            }
        }
        void Parse(ReadOnlyMemory<byte> bytes,long min,string defaultModel)
        {
            ReadOnlySpan<byte> prefix=bytes.Span[..Math.Min(bytes.Length,185)];
            bool usage=prefix.IndexOf("\"type\":\"token_usage_record\""u8)>=0;
            if(!usage && prefix.IndexOf("\"type\":\"task_complete\""u8)<0 &&
                prefix.IndexOf("\"type\":\"task_started\""u8)<0) return;
            using var doc=JsonDocument.Parse(bytes);
            var obj=doc.RootElement;
            var p=Prop(obj,"payload");
            long at=Stamp(bytes.Span);
            if(at<min) return;
            string tid=Str(p,"turn_id");
            if(tid=="")return;
            if(Str(obj,"type")=="event_msg") {
                if(Str(p,"type")=="task_started") boundary=at;
                if(Str(p,"type")=="task_complete" && pending.Remove(tid,out var turn)){
                    var ms=Num(p,"duration_ms"); var first=Num(p,"time_to_first_token_ms");
                    turns.Add(turn with {At=at,Ms=ms>0?ms:null,First=first>0?first:null});
                    boundary=at;
                }
                return;
            }
            if(Str(obj,"type")!="token_usage_record" || Str(p,"thread_id")!=source.Id)return;
            string model=Str(p,"model");
            if(model=="")model=defaultModel;
            string key=Str(p,"response_id");
            var u=Prop(p,"usage"); var total=Prop(p,"turn_token_usage");
            if(key=="")key=tid+"-"+at+"-"+Num(total,"output_tokens");
            if(!keys.Add(key))return;
            Measure Row(JsonElement a) => new(at,source,model,Num(a,"output_tokens"),Num(a,"input_tokens"),
                Num(a,"cached_input_tokens"),Num(a,"reasoning_output_tokens"),null);
            var row=Row(u);
            req.Add((row,boundary,key));
            boundary=at;
            if(Num(total,"output_tokens")>0) pending[tid]=Row(total);
            else if(pending.TryGetValue(tid,out var prev)) pending[tid]=row with {
                Output=prev.Output+row.Output,Input=prev.Input+row.Input,
                Cached=prev.Cached+row.Cached,Thinking=prev.Thinking+row.Thinking};
            else pending[tid]=row;
        }
        internal void Append(Reading snapshot, long min, SortedSet<(long At,bool Done)>? events)
        {
            req.RemoveAll(x=> { if(x.Row.At>=min-300000)return false;keys.Remove(x.Key);return true; });
            turns.RemoveAll(x=>x.At<min);
            foreach(var k in pending.Where(x=>x.Value.At<min-300000).Select(x=>x.Key).ToList())pending.Remove(k);
            snapshot.Turns.AddRange(turns);
            foreach(var (row,after,_) in req)
            {
                if(row.At<min || row.Output<=0)continue;
                long? duration=null;
                if(events!=null && row.At>after){
                    var span=events.GetViewBetween((Math.Max(after+1,row.At-3600000),false),(row.At,true));
                    var start=span.FirstOrDefault(x=>!x.Done).At;
                    var finish=span.LastOrDefault(x=>x.Done).At;
                    // Require both ends; incomplete or coalesced events can otherwise yield enormous speeds.
                    if(start>0 && finish-start>=500 && row.At-finish<=1500 && !span.Min.Done && span.Max.Done &&
                        span.Count(x=>x.Done)==span.Count(x=>!x.Done))
                        duration=finish-start;
                }
                snapshot.Requests.Add(row with {Ms=duration});
            }
        }
    }
}
