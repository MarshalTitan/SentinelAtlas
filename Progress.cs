using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using Lumina.Excel.Sheets;
using Pending = FFXIVClientStructs.FFXIV.Client.Game.UI.PlayerState;
using Ui = FFXIVClientStructs.FFXIV.Client.Game.UI.UIState;
using QuestManager = FFXIVClientStructs.FFXIV.Client.Game.QuestManager;

namespace SentinelAtlas;

internal sealed partial class Feature
{
    private World atlas=new();
    private uint current,currentMap,browse,mapId;
    private Objective? selected;
    private Spot? here;
    private Zone? Zone=>atlas.Zones.GetValueOrDefault(browse);
    private bool failed,follow=true;
    private long nextScan,lastRead,localAt,refreshView;
    private int scan,localScan,offset,browseAt,expansion,region,status,layer;
    private string[] expansions=["All expansions"], regions=["All regions"];
    private string query="",mapQuery="",pendingQuery="";
    private Dictionary<string,HashSet<uint>>? shared;
    private Objective[] rows=[];
    private Zone[] zones=[];
    private Objective[] recommended=[];
    private string? lastPage;
    private void Invalidate(){ lastPage=null;refreshView=overlayRefreshAt=0; }
    internal void Install(World world)
    {
        atlas=world; failed=world.Zones.Count==0;
        scan=localScan=0;nextScan=localAt=0;
        expansions=["All expansions",..atlas.Zones.Values.OrderBy(x=>x.Version).Select(x=>x.Expansion).Distinct()];
        Browse(current,true);
        if(pendingQuery!="")
        {
            var route=pendingQuery;pendingQuery="";
            Locate(route);
        }
    }
    internal void Travel(uint id)
    {
        ClearRoute(); current=id; currentMap=0; here=null;
        if(follow) Browse(current,true);
        localAt=0;localScan=0;tickAt=0;
        Refresh();
    }
    internal void Browse(uint id,bool auto=false)
    {
        ClearRoute();follow=auto; browse=id;
        selected=null; offset=0; mapQuery="";
        mapId=Zone is not {} z ? 0 : z.Maps.Contains(currentMap) && id==current ? currentMap : z.Map!=0?z.Map:z.Maps.FirstOrDefault();
        Invalidate(); localScan=0; localAt=0;
    }
    internal uint Browsing=>browse;
    internal bool Locate(string q)
    {
        if(Book==null || string.IsNullOrWhiteSpace(q) || q.Length>100 || q.Any(char.IsControl)) return false;
        q=q.Trim();
        if(atlas.Zones.Count==0) { pendingQuery=q;BeginLoad();return true; }
        if(uint.TryParse(q,out uint id) && atlas.Zones.ContainsKey(id))
        { Browse(id);settings.Page=2; }
        else if(atlas.Zones.Values.FirstOrDefault(x=>x.Name.Equals(q,StringComparison.OrdinalIgnoreCase)) is {} zone)
        {Browse(zone.Id);settings.Page=2;}
        else { query=q; settings.Page=3;offset=layer=status=0; allZones=true;Invalidate(); }
        SaveSoon();return true;
    }
    public bool Command(string args)
    {
        if (args.Equals("overlay",StringComparison.OrdinalIgnoreCase) && Book is {} j)
        { j.Overlay=!j.Overlay; BeginLoad();Changed();return true; }
        if (args.StartsWith("find ",StringComparison.OrdinalIgnoreCase)){Locate(args[5..]);return false;}
        settings.Page=args.ToLowerInvariant() switch {
            "dashboard"=>0,"world"=>1,"map"=>2,"objectives"=>3,"pins"=>4,"duo"=>5,"plugins"=>6,"routes"=>7,
            "here"=>0, _=>settings.Page };
        if(args.Equals("here",StringComparison.OrdinalIgnoreCase)) Browse(current,true);
        SaveSoon();return false;
    }
    private void Sample(Journal j,long now)
    {
        if (atlas.Measured.Count==0 || data==null || unlock==null || now<nextScan && now<localAt) return;
        var started=Stopwatch.GetTimestamp();
        int n=0;
        void Read(Objective row)
        {
            if(!row.Measured || row.Reading==State.Complete) return;
            State observed;
            try { observed=Probe(row); }
            catch { observed=State.Unavailable; }
            if(atlas.Observe(row,observed,j,Clock())) SaveSoon();
        }
        if(now>=localAt && Zone is {} z)
        {
            while(localScan<z.Entries.Count && n++<32 && Stopwatch.GetElapsedTime(started).TotalMilliseconds<.35)
                Read(z.Entries[localScan++]);
            if(localScan>=z.Entries.Count){localScan=0;localAt=now+4000;}
        }
        if(now>=nextScan)
        {
            while(scan<atlas.Measured.Count && n++<56 && Stopwatch.GetElapsedTime(started).TotalMilliseconds<.5)
                Read(atlas.Measured[scan++]);
            if(scan>=atlas.Measured.Count){scan=0;nextScan=now+60000;}
        }
    }
    private unsafe State Probe(Objective row)
    {
        uint id=row.Id;
        bool? value=row.Type switch
        {
            Entry.Current=>unlock!.IsAetherCurrentUnlocked(data!.GetExcelSheet<AetherCurrent>().GetRow(id)),
            Entry.Aetheryte=>Ui.Instance()==null ? null:Ui.Instance()->IsAetheryteUnlocked(id),
            Entry.Quest or Entry.Unlock=>unlock!.IsQuestCompleted(data!.GetExcelSheet<Quest>().GetRow(id)),
            Entry.Adventure=>unlock!.IsAdventureComplete(data!.GetExcelSheet<Adventure>().GetRow(id)),
            Entry.Fish or Entry.BigFish=>Pending.Instance()==null || !Pending.Instance()->IsLoaded ? null:Pending.Instance()->IsFishCaught(id),
            Entry.Spell=>unlock!.IsAozActionUnlocked(data!.GetExcelSheet<AozAction>().GetRow(id)),
            Entry.Achievement=>!unlock!.IsAchievementListLoaded ? null:unlock.IsAchievementComplete(data!.GetExcelSheet<Achievement>().GetRow(id)),
            Entry.Mount=>unlock!.IsMountUnlocked(data!.GetExcelSheet<Mount>().GetRow(id)),
            Entry.Minion=>unlock!.IsCompanionUnlocked(data!.GetExcelSheet<Companion>().GetRow(id)),
            Entry.Music=>unlock!.IsOrchestrionUnlocked(data!.GetExcelSheet<Orchestrion>().GetRow(id)),
            Entry.Triad=>Ui.Instance()==null ? null:Ui.Instance()->IsTripleTriadNpcBeaten(id),
            Entry.Gather=>QuestManager.Instance()==null || id>ushort.MaxValue?null:QuestManager.IsGatheringItemGathered((ushort)id),
            _=>null
        };
        return value switch { true=>State.Complete,false=>State.Missing,null=>State.Unverified };
    }
    internal IEnumerable<Objective> Pinned(Journal j)=>j.Pins.Select(k=>atlas.ByKey.GetValueOrDefault(k)).OfType<Objective>();
    internal void LoadShared()
    {
        shared=null; Invalidate();
        if(Book?.Duo!=true || !Ready || ipc==null) return;
        try
        {
            var provider=ipc.GetIpcSubscriber<string>("Sentinel.SentinelDuo.SharedMissing.v1");
            if(provider.HasFunction && provider.InvokeFunc() is { Length:>1 and <524288 } json)
                shared=JsonSerializer.Deserialize<Dictionary<string,HashSet<uint>>>(json);
        }
        catch { shared=null; }
    }

    internal void Lookup(string plugin,uint id)
    {
        try
        {
            var provider=ipc?.GetIpcSubscriber<uint,bool>($"Sentinel.Sentinel{plugin}.Lookup.v1");
            if(provider?.HasFunction==true && provider.InvokeFunc(id))return;
        }
        catch { }
        Tell($"{plugin} is unavailable or has no matching entry.");
    }
    private sealed record Drop(uint Item,uint NameId,int Level,uint Map,float X,float Y);
    private sealed record Listing(uint Item,string Name,uint Shop,string Vendor,uint Currency,int Cost,int Yield,int Held,bool? Owned,
        uint Territory,uint Npc,uint Map,float X,float Y);
    private sealed record Offers(string Status, Listing[]? Rows,int Total);
    private readonly Dictionary<uint,int> offerPage=[];
    private void Sources(Zone z)
    {
        if(!Ready || ipc==null || data==null) { Tell("Return to the field to read optional sources.");return; }
        int added=0,opened=0;
        try
        {
            var drops=ipc.GetIpcSubscriber<uint,string>("Sentinel.SentinelWorkshop.Drops.v1");
            if(drops.HasFunction && mapId!=0 && atlas.Maps.TryGetValue(mapId,out var map) && drops.InvokeFunc(mapId) is {Length:>1 and <524288} json)
            {
                var list=JsonSerializer.Deserialize<Drop[]>(json);
                if(list!=null)
                {
                    opened++;
                    foreach(var d in list.Take(512))
                    {
                        if(d.Map!=map.Id || d.Item==0 || d.NameId==0 || !(d.X>1 && d.Y>1))continue;
                        var item=data.GetExcelSheet<Item>().GetRowOrDefault(d.Item)?.Name.ExtractText();
                        var monster=data.GetExcelSheet<BNpcName>().GetRowOrDefault(d.NameId)?.Singular.ExtractText();
                        if(!string.IsNullOrWhiteSpace(item) && !string.IsNullOrWhiteSpace(monster) && map.FromCoords(d.X,d.Y) is {} pos &&
                            atlas.AddReference(new(z.Id,Entry.Drop,d.Item,item,$"{monster} · Lv. {d.Level} · Possible drop, Workshop source",pos,d.Item)))added++;
                    }
                }
            }
        }
        catch { }
        try
        {
            var offers=ipc.GetIpcSubscriber<string,string>("Sentinel.SentinelExchange.Order.v1");
            if(offers.HasFunction && offers.InvokeFunc(JsonSerializer.Serialize(new{Op="search",Territory=z.Id,Offset=offerPage.GetValueOrDefault(z.Id)})) is {Length:>1 and <1048576} json &&
                JsonSerializer.Deserialize<Offers>(json) is {Status:"Completed",Rows:{} list} page)
            {
                opened++;
                int position=offerPage.GetValueOrDefault(z.Id)+list.Length;
                offerPage[z.Id]=position<page.Total?position:0;
                foreach(var l in list.Take(512))
                {
                    if(l.Territory!=z.Id || l.Item==0)continue;
                    var name=data.GetExcelSheet<Item>().GetRowOrDefault(l.Item)?.Name.ExtractText();
                    if(string.IsNullOrWhiteSpace(name))continue;
                    var currency=data.GetExcelSheet<Item>().GetRowOrDefault(l.Currency)?.Name.ExtractText();
                    var pos=z.Maps.Contains(l.Map)&&l.X>1&&l.Y>1?atlas.Maps.GetValueOrDefault(l.Map)?.FromCoords(l.X,l.Y):null;
                    if(atlas.AddReference(new(z.Id,Entry.Reward,l.Item,name,$"{Clean(l.Vendor??"")} · {l.Cost:N0} {currency} for {l.Yield} · Check live pricing in Exchange.",pos,l.Item))) added++;
                }
            }
        }
        catch { }
        Invalidate(); Tell(opened==0?"No compatible provider available. Local objectives remain available.":$"{added} new sources · {opened} connected."+(offerPage.GetValueOrDefault(z.Id)>0?" Click again for more.":""));
    }
    private void Open(Objective row)
    {
        if(!Ready || row.At is not {} at || gui==null || !atlas.Zones[row.Zone].Maps.Contains(at.Map)) { Tell("No verified map link available.");return; }
        try
        {
            bool ok=gui.OpenMapWithMapLink(new Dalamud.Game.Text.SeStringHandling.Payloads.MapLinkPayload(row.Zone,at.Map,
                checked((int)(at.World.X*1000)),checked((int)(at.World.Y*1000))));
            Tell(ok?"Map link opened.":"Map unavailable.");
        }
        catch {Tell("Map link unavailable in this area.");}
    }
}
