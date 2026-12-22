using System.Numerics;
using System.Text.Json;
using Dalamud.Bindings.ImGui;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using SentinelCore.Ipc;
using SentinelCore.UI;
using static SentinelCore.UI.Obsidian;

namespace SentinelAtlas;

internal sealed record Leg(Objective Target, Spot? From, bool Transfer, Objective? Arrival, uint? Fare)
{
    public float? Distance => Target.At?.Dist(From) is float d && d<float.MaxValue ? d:null;
    public bool Passes(Spot? p,float radius)
    {
        if(p==null || Target.At is not {} end || end.Map!=p.Map)return false;
        if(From==null || From.Map!=p.Map)return end.Dist(p)<=radius;
        var v=end.World-From.World;
        float t=v.LengthSquared()==0 ? 0 : Math.Clamp(Vector2.Dot(v,p.World-From.World)/v.LengthSquared(),0,1);
        return Vector2.DistanceSquared(p.World,From.World+t*v)<=radius*radius;
    }
}

internal static class Itinerary
{
    internal const int Limit=48;
    // Prefer the active map, then stay within a territory. Inter-map distance is never inferred from local coordinates.
    internal static Leg[] Build(World w,IEnumerable<Objective> selected,uint zone,Spot? at,
        Dictionary<uint,uint> fares,bool mutual=false,bool keepOrder=false)
    {
        var result=new List<Leg>();
        var pool=selected.DistinctBy(o=>o.Key).Take(Limit).Select(o=>(o,entry:w.NearestAetheryte(o))).ToList();
        uint anchor=zone;
        Spot? pivot=at;
        if(mutual){anchor=0;pivot=null;}
        while(pool.Count>0)
        {
            var next=keepOrder?pool[0]:pool.OrderBy(p=>p.o.Zone==anchor?0:1)
                .ThenBy(p=>p.o.At==null?2:p.o.At.Map==pivot?.Map?0:1)
                .ThenBy(p=>p.o.Zone!=anchor&&!mutual&&p.entry!=null?fares.GetValueOrDefault(p.entry.Id,uint.MaxValue):uint.MaxValue)
                .ThenBy(p=>p.o.Zone)
                .ThenBy(p=>p.o.At?.Map)
                .ThenBy(p=>p.o.At?.Dist(p.o.Zone==anchor&&p.o.At?.Map==pivot?.Map?pivot:mutual?null:p.entry?.At)??float.MaxValue)
                .ThenBy(p=>p.o.Key,StringComparer.Ordinal).First();
            var o=next.o;
            bool transfer=zone!=o.Zone;
            var gate=transfer?next.entry:null;
            var from=transfer?gate?.At:at;
            result.Add(new(o,from,transfer,gate,gate!=null&&fares.TryGetValue(gate.Id,out var cost)?cost:null));
            pool.Remove(next);
            zone=anchor=o.Zone;
            at=pivot=o.At;
        }
        return result.ToArray();
    }
    internal static IEnumerable<Objective> Along(World w,Leg[] legs)
    {
        var planned=legs.Select(l=>l.Target.Key).ToHashSet();
        foreach(var leg in legs)
        foreach(var o in w.Zones[leg.Target.Zone].Entries)
            if(o.Reading==State.Missing && leg.Passes(o.At,60) && planned.Add(o.Key))yield return o;
    }
}

internal sealed partial class Feature
{
    private PlanningPort? planning;
    private ICommandManager? commandManager;
    private readonly Dictionary<uint,uint> fares=[];
    private Leg[] trip=[];
    private Objective[] detours=[];
    private string routeName="";
    private int tripPage;
    private bool mutualTrip;
    private long requestedByHub;
    private string pendingBuild="";
    private string openCommand="";
    private uint findItem;
    private void ForgetTrip()
    {
        fares.Clear();trip=[];detours=[];routeName=pendingBuild=openCommand="";
        findItem=0;tripPage=0;mutualTrip=false;requestedByHub=0;
    }
    internal void ConnectPlanning(IDalamudPluginInterface pi,ICommandManager commands,Action reveal)
    {
        commandManager=commands;
        planning=new(pi,"SentinelAtlas",Suggestions,id=>{
            if(Book==null || !Live || framework?.IsInFrameworkUpdateThread!=true)return false;
            pendingQuery="";query=id.ToString();settings.Page=3;offset=layer=status=0;allZones=true;
            BeginLoad();Changed();reveal();return true;
        },()=>Book is {} b && Live?JsonSerializer.Serialize(new{b.Speed,b.Delay}):"",
        (text,apply)=>{
            if(Book is not {} b || !Live || framework?.IsInFrameworkUpdateThread!=true)return false;
            try
            {
                using var document=JsonDocument.Parse(text);
                var p=document.RootElement;
                if(p.EnumerateObject().Count()!=2 || !p.GetProperty("Speed").TryGetInt32(out int speed) ||
                    !p.GetProperty("Delay").TryGetInt32(out int delay) || speed is <1 or >30 || delay is <0 or >300)return false;
                if(apply){b.Speed=speed;b.Delay=delay;Changed();}
                return true;
            }
            catch{return false;}
        });
    }
    private uint Job=>objects?.LocalPlayer?.ClassJob.RowId??0;
    private IEnumerable<ActivityOffer> Suggestions()
    {
        if(!Ready || Book is not {} j || framework?.IsInFrameworkUpdateThread!=true)yield break;
        BeginLoad();requestedByHub=Environment.TickCount64+6500;
        var local=current;
        var job=Job;
        foreach(var group in atlas.Measured.Where(o=>o.Reading==State.Missing && (o.Zone==local || j.Pins.Contains(o.Key)))
            .GroupBy(o=>o.Zone).Take(12))
        {
            var list=group.OrderByDescending(o=>j.Pins.Contains(o.Key)).ThenByDescending(o=>job>0&&job==o.Job)
                .ThenBy(o=>o.At?.Dist(here)??float.MaxValue).Take(4).ToArray();
            var o=list[0];
            var travel=o.Zone==local && o.At?.Dist(here) is float d && d<float.MaxValue ?
                (int)Math.Ceiling(d/(60*j.Speed)):0;
            yield return new("Collection",Clean(o.Name)+" · "+Clean(atlas.Zones[o.Zone].Name),
                $"{list.Length} verified gaps in one territory · allow 5 min each"+(travel==0?" · travel unknown":""),
                Clean(string.Join(" · ",list.Select(x=>x.Caption).Distinct()),150),5*list.Length,
                Value:j.Pins.Contains(o.Key)?75:45,Objectives:list.Length,RowId:o.Id,Territory:o.Zone,Job:o.Job,TravelMinutes:travel);
        }
    }
    private unsafe void ReadFares()
    {
        fares.Clear();
        if(!Ready)return;
        try
        {
            var tele=Telepo.Instance();
            if(tele==null)return;
            tele->UpdateAetheryteList();
            foreach(var p in tele->TeleportList)
                if(p.SubIndex==0 && p.AetheryteId>0)fares[p.AetheryteId]=(uint)p.GilCost;
        }
        catch{fares.Clear();}
    }
    private IEnumerable<Objective> Needed()
    {
        Dictionary<uint,int> needs=[];
        foreach(string id in new[]{"Workshop","Leves","Glamour","Exchange","Goals"})
        {
            try
            {
                var gate=ipc?.GetIpcSubscriber<string>($"Sentinel.Sentinel{id}.Needs.v1");
                if(gate?.HasFunction==true && gate.InvokeFunc() is {Length:>1 and <=262144} text &&
                    JsonSerializer.Deserialize<Dictionary<uint,int>>(text) is {} rows)
                    foreach(var row in rows.Where(p=>p.Key>0 && p.Value>0).Take(512))needs.TryAdd(row.Key,row.Value);
            }
            catch{/* Missing optional providers do not invalidate other sources. */}
        }
        return atlas.ByKey.Values.Where(o=>needs.ContainsKey(o.Item) &&
            o.Type is Entry.Gather or Entry.Fish or Entry.BigFish or Entry.Drop or Entry.Reward)
            .OrderByDescending(o=>o.Zone==current).ThenBy(o=>o.At==null).ThenBy(o=>o.At?.Dist(here)??float.MaxValue)
            .DistinctBy(o=>o.Item);
    }
    private void BuildTrip(IEnumerable<Objective> choices,bool duo=false,bool keepOrder=false)
    {
        trip=Itinerary.Build(atlas,choices,current,here,fares,duo,keepOrder);
        detours=duo?[]:Itinerary.Along(atlas,trip).Take(4).ToArray();
        tripPage=0;mutualTrip=duo;
        if(trip.Length==0)Tell("No matching stops. Check your filters, readings or optional providers.");
    }
    private void RouteUpdate(Journal j)
    {
        if(mutualTrip && (!j.Duo || shared==null || settings.Page!=7 || trip.Any(x=>!x.Target.IsShared(shared))))ForgetTrip();
        if(openCommand!="")
        {
            var cmd=openCommand;openCommand="";
            try{if(commandManager?.ProcessCommand(cmd)!=true)Tell("That plugin is unavailable.");}
            catch{Tell("That plugin is unavailable.");}
        }
        if(findItem>0)
        {
            var item=findItem;findItem=0;
            if(ipc==null || !PlanningPort.Find(ipc,"SentinelInventory",item))Tell("Inventory lookup unavailable.");
        }
        if(pendingBuild=="")return;
        var request=pendingBuild;pendingBuild="";
        if(request=="duo")LoadShared();
        var job=Job;
        IEnumerable<Objective> selection=request switch
        {
            "pins"=>Pinned(j).Where(o=>atlas.Status(o,j) is not(State.Complete or State.Reviewed)).OrderByDescending(o=>o.Zone==current),
            "near"=>atlas.Measured.Where(o=>o.Zone==current && o.Reading==State.Missing).OrderBy(o=>o.At?.Dist(here)??float.MaxValue),
            "job"=>atlas.Measured.Where(o=>job!=0 && o.Job==job && o.Reading==State.Missing)
                .OrderByDescending(o=>o.Zone==current).ThenBy(o=>o.At?.Dist(here)??float.MaxValue),
            "duo"=>atlas.Measured.Where(o=>o.IsShared(shared)).OrderBy(o=>o.Key,StringComparer.Ordinal),
            "needs"=>Needed(),
            "refresh"=>trip.Select(l=>l.Target),
            _=>j.Routes.TryGetValue(request[1..],out var ids)?
                ids.Select(k=>atlas.ByKey.GetValueOrDefault(k)).OfType<Objective>():[]
        };
        ReadFares();
        BuildTrip(selection,request=="duo",request.StartsWith('@'));
    }

    private void Routes(ObsidianCanvas c,Journal j)
    {
        var w=(c.Width-28)/3;
        float y=103;
        Heading(c,"Collection routes","Build up to 48 stops. Select any stop to review its requirements and map.",185);
        if(c.Button("report","Report issue",c.Width-171,9,168,44))
            Tell(ipc!=null && PlanningPort.Report(ipc,"SentinelAtlas")?"Opened Rewind.":"Rewind unavailable.");
        void Choose(string key,string label,int col)
        {
            if(c.Button(key,label,4+(w+10)*col,y,w,42))pendingBuild=key;
        }
        void Info(string value,uint color=Silver)
        {
            c.Text(value,5,y+15,18,c.Width-10,color);
            y+=34;
        }
        Choose("pins","My pins",0);Choose("near","Nearby gaps",1);Choose("job","Current job",2);y+=51;
        Choose("needs","Planned items",0);
        if(j.Duo)Choose("duo","Duo gaps",1);
        else if(c.Button("enableDuo","Duo settings",w+14,y,w,42)){settings.Page=5;SaveSoon();}
        if(!mutualTrip && trip.Length>0)Choose("refresh","Recalculate",2);
        y+=53;
        Info("Current job matches MIN, BTN, FSH or BLU. Planned items use available local reservations.");
        Info("Travel estimates use straight lines. Recalculate when you change maps.");
        int speed=j.Speed,delay=j.Delay;
        Field(c,y,"Yalms / second",()=>{if(ImGui.SliderInt("##speed",ref speed,1,30)){j.Speed=Math.Clamp(speed,1,30);SaveSoon();}});
        y+=46;
        Field(c,y,"Transfer seconds",()=>{if(ImGui.SliderInt("##delay",ref delay,0,300)){j.Delay=Math.Clamp(delay,0,300);SaveSoon();}});
        y+=56;
        if(trip.Length>0)
        {
            var seconds=trip.Sum(l=>(l.Distance??0)/j.Speed+(l.Transfer?j.Delay:0));
            int gaps=trip.Count(l=>l.Distance==null);
            int unknown=trip.Count(l=>l.Transfer&&l.Fare==null);
            Metric(c,y,0,"Stops · territories",$"{trip.Length} · {trip.DistinctBy(l=>l.Target.Zone).Count()}");
            Metric(c,y,1,"Travel estimate",$"{seconds/60:0.#} min"+(gaps>0?" + ?":""));
            Metric(c,y,2,"Origin quotes",$"{trip.Sum(l=>(long)(l.Fare??0)):N0} gil"+(unknown>0?" + ?":""));
            y+=118;
            Info($"Costs at build origin only. {unknown} transfers unpriced · {gaps} leg distances unknown.",Gold);
            if(mutualTrip)Info("Duo route · mutual gaps only. Rebuild on each client. No shared stops saved.",Mint);
            else
            {
                c.Cursor(4,y);ImGui.SetNextItemWidth((c.Width-210)*c.Scale);
                ImGui.InputTextWithHint("##itinerary","Name a new route",ref routeName,41);
                if(c.Button("store","Save new route",c.Width-198,y,194,42))
                {
                    var name=Clean(routeName,40);
                    if(name=="" || j.Routes.Count>=16 || !j.Routes.TryAdd(name,trip.Select(l=>l.Target.Key).ToList()))
                        Tell("Use a new name or remove an older route. Maximum 16.");
                    else{routeName="";Changed("Saved for this character.");}
                }
                y+=59;
            }
            tripPage=Math.Clamp(tripPage,0,(trip.Length-1)/5*5);
            var legs=trip;
            for(int i=tripPage;i<Math.Min(legs.Length,tripPage+5);++i)
            {
                var leg=legs[i];
                var o=leg.Target;
                var zone=atlas.Zones[o.Zone];
                var state=atlas.Status(o,j);
                string tripText=leg.Distance is float d?$" · {d:0} yalms":" · distance unknown";
                if(leg.Transfer)tripText+=" · "+(leg.Arrival?.Name??"arrival unknown")+(leg.Fare is uint fare?$" ({fare:N0} gil)":"");
                c.Fill(0,y,c.Width,122,Panel,10);
                c.Text($"{i+1}. {o.Name}",14,y+20,22,c.Width-176,Tint(state),true);
                c.Text($"{zone.Name} · {o.At?.Coords??"unplaced"}{tripText}",14,y+53,18,c.Width-160,Silver);
                c.Text($"{state} · {o.Caption} · {o.Details}",14,y+90,18,c.Width-160,Silver);
                if(c.Hit("target"+i,0,y,c.Width-149,115))Select(o);
                if(o.Item>0 && c.Button("inventory"+i,"Inventory",c.Width-140,y+8,130,42))findItem=o.Item;
                if(o.Type==Entry.Spell && c.Button("azure"+i,"Azure",c.Width-140,y+8,130,42))openCommand="/sazure";
                if(o.Type==Entry.Achievement && c.Button("goals"+i,"Goals",c.Width-140,y+8,130,42))openCommand="/sgoals achievements";
                if(!mutualTrip && c.Button("drop"+i,"Remove",c.Width-140,y+64,130,42))
                {
                    BuildTrip(legs.Where(l=>l.Target.Key!=o.Key).Select(l=>l.Target),keepOrder:true);
                    break;
                }
                y+=131;
            }
            Pager(c,y,ref tripPage,trip.Length,5);y+=54;
            if(trip.Length<Itinerary.Limit && detours.Length>0)
            {
                Info("Also within 60 yalms of this route · select to add",Mint);
                foreach(var o in detours)
                {
                    if(o.Reading!=State.Missing)continue;
                    if(c.Button("add"+o.Key,$"+ {o.Name} · {atlas.Zones[o.Zone].Name}",4,y,c.Width-8,42))
                    {BuildTrip(trip.Select(x=>x.Target).Append(o));break;}
                    y+=50;
                }
            }
        }
        Info($"Saved routes · {j.Routes.Count}/16",Mint);
        foreach(var pair in j.Routes.ToArray())
        {
            if(c.Button("load"+pair.Key,$"{pair.Key} · {pair.Value.Count} stops",4,y,c.Width-150,42))
            { pendingBuild="@"+pair.Key;routeName=pair.Key; }
            if(c.Button("remove"+pair.Key,"Delete",c.Width-139,y,135,42))
            { j.Routes.Remove(pair.Key);Changed(); }
            y+=51;
        }
        End(c,y);
    }
}
