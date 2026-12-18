using TokenPulse;
using System.Text.Json;
using System.Diagnostics;
using static System.Console;

var watch = Stopwatch.StartNew();
var live = new LogReader();
foreach (int run in new[] {1,2})
{
    var reading = live.Read();
    WriteLine($"LIVE {run} {watch.ElapsedMilliseconds}ms, active={reading.Requests.Select(x => x.Source.Id).Distinct().Count()}, requests={reading.Requests.Count}, timed={reading.Requests.Count(x => x.Ms > 0)}, aggregate={Measure.Mean(reading.Requests):F2}, turns={reading.Turns.Count}, timed turns={reading.Turns.Count(x => x.Ms > 0)}, TTFT={reading.Turns.Count(x => x.First > 0)}, warnings={reading.Warnings.Count}");
    watch.Restart();
}
if (args.Contains("live-only")) return;

RunTests();

static void RunTests()
{
    var passed=0;
    void Check(string what, bool good)
    {
        if (!good) throw new Exception("FAILED " + what);
        passed++; WriteLine("PASS "+what);
    }

    var session=new Session(Guid.NewGuid().ToString(),"Test",false);
    var file=Path.Combine(AppContext.BaseDirectory,"fixture-"+session.Id+".jsonl");
    var now=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    var start=now-30000;
    var min=now-3600000;
    var journal=new LogReader.Journal(file,session);
    string Line(long delta,string type,object payload) => JsonSerializer.Serialize(new {
        timestamp=DateTimeOffset.FromUnixTimeMilliseconds(start+delta).UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'"),
        type, payload
    })+"\n";
    string Open(string turn,long delta=0) => Line(delta,"event_msg",new {type="task_started",turn_id=turn});
    string Close(string turn,long delta=8000, int duration=8000, int first=1100, int length=0) =>
        Line(delta,"event_msg",new {type="task_complete",turn_id=turn,last_agent_message=new string('a',length),
            duration_ms=duration, time_to_first_token_ms=first});
    string Request(long delta,string turn,string key,int output,int rollup=0,string model="",string? thread=null) =>
        Line(delta,"token_usage_record",new {
            thread_id=thread??session.Id,turn_id=turn,response_id=key,model,
            usage=new {input_tokens=100,cached_input_tokens=20,output_tokens=output,reasoning_output_tokens=8},
            turn_token_usage=rollup==0?null:new {input_tokens=220,cached_input_tokens=35,output_tokens=rollup,reasoning_output_tokens=18}
        });
    Reading Scan(SortedSet<(long At,bool Done)>? marks=null,long? minimum=null)
    {
        var result=new Reading(now, new(), new(), new());
        journal.Poll(minimum??min,"fallback");
        journal.Append(result,minimum??min,marks);
        return result;
    }
    SortedSet<(long At,bool Done)> Events(params int[] offsets) =>
        new(offsets.Select(x=>(start+Math.Abs(x),x<0)));

    try
    {
        var missing = new LogReader(Path.Combine(AppContext.BaseDirectory, "missing-"+session.Id)).Read();
        Check("missing Codex home",missing.Requests.Count==0 && missing.Warnings.Count>0);
        var noDb = new LogReader(AppContext.BaseDirectory).Read();
        Check("missing SQLite files",noDb.Requests.Count==0 && noDb.Warnings.Count>=1);
        File.WriteAllText(file,"");
        Check("empty file",Scan().Requests.Count==0);
        var a=Request(3100,"t1","first",100,100,"model-1");
        var b=Request(7300,"t1","second",180,280);
        var stamps=Events(1000,-1500,1510,-3000,4200,-7200);
        File.AppendAllText(file,Open("t1")+a[..50]);
        Check("first partial usage",Scan().Requests.Count==0);
        File.AppendAllText(file,a[50..^1]);
        Check("usage without newline waits",Scan().Requests.Count==0);
        File.AppendAllText(file,"\r\n"+a+b[..90]);
        var r=Scan(stamps);
        Check("CRLF and repeated response id",r.Requests.Count==1 && r.Requests.Single().Output==100);
        Check("multiple fragments in request",r.Requests[0].Ms==2000 && r.Requests[0].Rate==50);
        Check("metadata",r.Requests[0] is {Input:100,Cached:20,Thinking:8,Model:"model-1"});
        Check("no double count polling",Scan(stamps).Requests.Count==1);
        File.AppendAllText(file,b[90..]+Request(7400,"t1","foreign",200,0,"","another-id")+
            Close("t1")+Close("t1"));
        r=Scan(stamps);
        Check("multiple usage, foreign thread ignored",r.Requests.Count==2 && r.Requests[1].Ms==3000);
        Check("fallback model",r.Requests[1].Model=="fallback");
        Check("weighted mean",Measure.Mean(r.Requests)==56);
        Check("completed task, dedup, cumulative totals",r.Turns.Count==1 &&
            r.Turns[0] is {Output:280, Input:220, Cached:35, Thinking:18, First:1100, Ms:8000, Rate:35});
        Check("no events, count and totals retained",Scan().Requests.Count==2 && Measure.Mean(Scan().Requests)==null);
        Check("missing start",Scan(Events(-3000)).Requests[0].Ms==null);
        Check("missing end",Scan(Events(1000)).Requests[0].Ms==null);
        Check("last end missing",Scan(Events(1000,-1500,1510)).Requests[0].Ms==null);
        Check("first start missing",Scan(Events(-1200,1510,-3000)).Requests[0].Ms==null);
        Check("too short",Scan(Events(2750,-3000)).Requests[0].Ms==null);
        Check("stale finish",Scan(Events(100,-1500)).Requests[0].Ms==null);
        Check("filtered mean excludes untimed",Measure.Mean(Scan(Events(1000,-3000,4200)).Requests)==50);
        Check("window filter",Scan(stamps,start+3500).Requests.Count==1);
        File.AppendAllText(file,Open("t2",9000)+"{\"type\":\"token_usage_record\",bad\n"+new string('x',290000)+"\n"+
            Request(11000,"t2","",90)+Request(11000,"t2","",90)+Request(15000,"t2","",110)+Close("t2",16000,7000,0));
        r=Scan();
        Check("corrupt and oversized lines ignored",r.Requests.Count==4);
        Check("fallback task sum and no TTFT",r.Turns.Count==2 &&
            r.Turns[1] is {Output:200, Input:200, Cached:40, Thinking:16, Ms:7000, First:null});
        File.WriteAllText(file,Open("t3")+Request(2000,"t3","reset",130)+Close("t3"));
        r=Scan();
        Check("truncation and new scan",r.Requests.Count==1 && r.Turns.Count==1 && r.Requests[0].Output==130);
        var old=Request(-5000000,"old","past",5);
        File.WriteAllText(file,string.Concat(Enumerable.Repeat(old,1800))+Open("recent")+Request(2000,"recent","new",170)+Close("recent"));
        journal=new LogReader.Journal(file,session);
        r=Scan();
        Check("seek recent on oversized journal",r.Requests.Count==1 && r.Requests[0].Output==170 && r.Turns.Count==1);
        Check("expired records",Scan(null,now+1000000).Requests.Count==0);
        File.WriteAllText(file,Open("t4")+Request(2000,"t4","large",450)+Close("t4",length:20000));
        journal=new LogReader.Journal(file,session);
        r=Scan();
        Check("large task_complete",r.Requests.Count==1 && r.Turns.Count==1);
        var unbalanced=Scan(Events(100,600,-1950)).Requests.Single();
        Check("unbalanced starts rejected",unbalanced.Ms==null);
        WriteLine($"PASS total {passed}");
    }
    finally
    {
        File.Delete(file);
    }
}
