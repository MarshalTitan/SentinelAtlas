using Dalamud.Bindings.ImGui;
using SentinelCore.UI;
using static SentinelCore.UI.Obsidian;

namespace SentinelAtlas;

internal sealed partial class Feature
{
    public ObsidianPage[] Pages {get;} =
    [
        new(0,"Explore",ObsidianIcon.Grid),new(1,"World",ObsidianIcon.Layers),new(2,"Map",ObsidianIcon.Map),
        new(3,"Objectives",ObsidianIcon.List),new(4,"My pins",ObsidianIcon.Star),new(5,"Together",ObsidianIcon.Target,true),
        new(6,"Plugins",ObsidianIcon.Plug),new(7,"Routes",ObsidianIcon.Map)
    ];
    internal bool GridView;
    private bool allZones;
    private string zoneSearch="";
    private static readonly string[] Layers=["Flight","Quests","Sightseeing","Gathering","Fishing","Hunts","Vendors","Collectibles","Achievements","Monsters","Events"];
    private static readonly string[] Groups=["All layers",..Layers];
    private static readonly string[] States=["All statuses","Missing","Complete","Unverified","Reference","Reviewed","Unavailable","Pinned"];
    private int previous=-1;

    private static bool Match(string name,string term)=> name.Contains(term.Trim(),StringComparison.OrdinalIgnoreCase);
    private static uint Tint(State state)=> state switch { State.Complete=>Mint,State.Missing=>Gold,State.Unavailable=>Danger,State.Reviewed=>Blue,_=>Silver };
    private bool Rebuild(string key,int delay=1500)
    {
        var ms=Environment.TickCount64;
        if(lastPage==key && ms<refreshView)return false;
        lastPage=key;refreshView=ms+delay;return true;
    }
    private void Select(Objective o)
    {
        if(o.Zone!=browse)Browse(o.Zone);
        if(o.At!=null)mapId=o.At.Map;
        selected=o;offset=0;mapQuery="";
        settings.Page=2;Invalidate();SaveSoon();
    }
    private void Pin(Journal j,Objective o)
    {
        if(!j.Pins.Remove(o.Key))j.Pins.Add(o.Key);
        Changed();
    }
    private void Page(int page, ObsidianCanvas c, Journal j)
    {
        if(page!=previous) { previous=page;offset=0;Invalidate(); }
        if(page==6){Plugins(c);return;}
        if (atlas.Zones.Count==0)
        {
            Heading(c,failed?"Zone index unavailable":"Reading the world atlas",failed?"Check the game data and try again.":"Loading the local map and objective sheets.");
            if(failed && c.Button("retry","Retry",4,115,125,46)) {failed=false; BeginLoad();}
            End(c,185);return;
        }
        if(page==1) { Browser(c);return; }
        if(page==3) {Search(c,j);return;}
        if(page==4) {Pins(c,j);return;}
        if(page==5) {Together(c,j);return;}
        if(page==7) {Routes(c,j);return;}
        if(Zone is not {} z)
        {
            Heading(c,"Territory unavailable","No local map data for this area. Choose another territory.");
            if(c.Button("world","Browse world",5,120,204,44,ObsidianIcon.Map,Mint)){settings.Page=1;SaveSoon();}
            End(c,198);return;
        }
        if(page==2) {MapView(c,j,z);return;}
        Heading(c,follow?"Explore":"Exploring remotely",
            $"World · {atlas.All.Label}   /   {atlas.All.Pending:N0} unverified   /   {j.Pins.Count} pinned",320);
        if(!follow && c.Button("follow","Current zone",c.Width-318,8,157,47,ObsidianIcon.Target,Mint)) Browse(current,true);
        if(c.Button("browse","World",c.Width-149,8,147,47,ObsidianIcon.Layers)){settings.Page=1;SaveSoon();}
        var h=settings.Design.Compact?142:202;
        var banner=c.At(0,104,c.Width,h);
        art.Banner(banner,settings.Design,new(z.Id),z.Region);
        var width=c.Width-205;
        banner.Text(z.Expansion,24,h*.27f,20,width,Mint,true);
        banner.Text(z.Name,22,h*.5f,39,width,Ink,true);
        banner.Text(z.Region,24,h*.74f,22,width,Silver);
        if(banner.Button("map","Map",c.Width-153,h-64,132,44,ObsidianIcon.Map,Mint)){settings.Page=2;SaveSoon();}
        float y=120+h;
        var aggregate=atlas.Expansion.GetValueOrDefault(z.Version)??new();
        Metric(c,y,0,"Expansion",aggregate.Label);
        Metric(c,y,1,"This zone",z.Tally.Label);
        Metric(c,y,2,"Zone missing",z.Tally.Known>0?z.Tally.Missing.ToString():"—",Gold);
        y+=121;
        if(Rebuild("dashboard"))
        {
            recommended=z.Entries.Where(o=>o.Reading==State.Missing)
                .OrderByDescending(o=>j.Pins.Contains(o.Key)).ThenBy(o=>o.At?.Dist(here)??float.MaxValue)
                .ThenBy(o=>o.At==null).ThenBy(o=>o.Name).Take(4).ToArray();
        }
        bool wide=c.Width>=868;
        float left=wide?(c.Width-16)*.54f:c.Width;
        var a=Card(c.At(0,y,left,365),0,365,"Up next",ObsidianIcon.Target);
        if(a.Button("all","All",left-100,10,84,41,ObsidianIcon.List))
        {
            allZones=false;query="";status=layer=0;settings.Page=3;Changed();
        }
        if(recommended.Length==0)
        {
            a.Text(z.Tally.Pending>0?"Reading objectives…":"No confirmed gaps",20,129,23,left-40,Silver,true);
            a.Text("See All for reference entries and unknowns.",20,176,18,left-40,Silver);
        }
        int i=0;
        foreach(var o in recommended)
        {
            float top=66+73*i++;
            a.Dot(21,top+32,5,j.Pins.Contains(o.Key)?Mint:Gold);
            a.Text(o.Name,40,top+20,21,left-62,Ink,true);
            var distance=o.At?.Dist(here)??float.MaxValue;
            a.Text(o.Caption+"  ·  "+(distance<float.MaxValue?$"{distance:F0} yalms":o.At?.Coords??"No coordinates"),40,top+49,17,left-62,Silver);
            if(a.Hit(o.Key,12,top,left-24,69))Select(o);
        }
        float right=wide?c.Width-left-16:c.Width;
        var b=Card(c.At(wide?left+16:0,y+(wide?0:381),right,365),0,365,"Zone progress",ObsidianIcon.Pulse);
        var topTypes=layerStats;
        if(groupedZone!=z.Id || Environment.TickCount64>=nextGroups)
        {
            groupedZone=z.Id;nextGroups=Environment.TickCount64+1250;
            topTypes=layerStats=z.Entries.Where(o=>o.Reading is State.Complete or State.Missing).GroupBy(o=>o.Layer)
                .Select(g=>(g.Key,Done:g.Count(o=>o.Reading==State.Complete),Count:g.Count()))
                .OrderByDescending(g=>g.Count-g.Done).ThenBy(g=>g.Key).Take(5).ToArray();
        }
        i=0;
        foreach(var g in topTypes)
        {
            float cy=91+49*i++;
            b.Text(Layers[(int)g.Kind],16,cy,19,right*.41f,Ink);
            b.Meter(right*.47f,cy,right*.28f,(float)g.Done/g.Count,Mint);
            b.Text($"{g.Done}/{g.Count}",right*.76f,cy,17,right*.24f-16,Silver,align:1);
            if(b.Hit("group"+g.Kind,12,cy-22,right-24,43))
            { allZones=false;query="";status=0;layer=1+(int)g.Kind;settings.Page=3;Changed(); }
        }
        if(i==0)b.Text("No verified unlock readings yet.",16,132,19,right-32,Silver);
        b.Text($"{z.Tally.Pending:N0} unverified · {z.References:N0} references",16,334,17,right-32,Silver);
        y+=wide?381:762;
        if (z.MaxRank>0)
        {
            c.Text("Shared FATE",5,y+19,19,c.Width*.36f,Ink,true);
            c.Text(z.Shared?.Label??(j.SharedRanks.TryGetValue(z.Id,out var rank)&&rank>0?$"Manual · Rank {rank} / {z.MaxRank}":"Open the native Shared FATE tab to refresh"),
                c.Width*.39f,y+19,18,c.Width*.61f-7,Silver,align:1);
            if(c.Hit("fates",0,y,c.Width,38)&&z.Entries.FirstOrDefault(o=>o.Type==Entry.Rank) is {} rankRow) Select(rankRow);
            y+=45;
        }
        c.Text("Percentages count known completion flags for indexed objectives. References and manual reviews are excluded.",5,y+16,17,c.Width-10,Silver);
        y+=54;
        c.Text("Recent discoveries",5,y+18,25,c.Width-10,Ink,true);
        y+=55;
        if(j.Discoveries.Count==0){c.Text("New completions appear here after a confirmed change.",5,y+18,19,c.Width-10,Silver);y+=48;}
        foreach(var item in j.Discoveries.Take(4))
        {
            if(!atlas.ByKey.TryGetValue(item.Key,out var o))continue;
            c.Text(o.Name,7,y+18,20,c.Width-200,Mint);
            c.Text($"{item.At.LocalDateTime:g}",c.Width-192,y+18,18,188,Silver,align:1);
            if(c.Hit("recent"+item.Key,0,y,c.Width,39))Select(o);
            y+=44;
        }
        End(c,y);
    }
    private uint groupedZone;
    private long nextGroups;
    private (Layer Kind,int Done,int Count)[] layerStats=[];
    private void Browser(ObsidianCanvas c)
    {
        Heading(c,"World","Browse expansions and regions. Each location retains its own map and completion readings.",174);
        if(c.Button("current","Current",c.Width-159,10,152,45,ObsidianIcon.Target,Mint)){Browse(current,true);settings.Page=0;SaveSoon();}
        c.Cursor(2,110);ImGui.SetNextItemWidth((c.Width*.5f-10)*c.Scale);
        if(ImGui.Combo("##exp",ref expansion,expansions,expansions.Length))
        {region=0;browseAt=0;Invalidate();}
        if(Rebuild("world",60000))
        {
            var view=atlas.Zones.Values.Where(z=>expansion==0 || z.Expansion==expansions[expansion]);
            regions=["All regions",..view.Select(z=>z.Region).Distinct().Order()];
            region=Math.Clamp(region,0,regions.Length-1);
            zones=view.Where(z=>(region==0 || z.Region==regions[region]) && (Match(z.Name,zoneSearch)||Match(z.Region,zoneSearch)||z.Id.ToString()==zoneSearch))
                .OrderBy(z=>z.Version).ThenBy(z=>z.Region).ThenBy(z=>z.Name).ThenBy(z=>z.Id).ToArray();
        }
        c.Cursor(c.Width*.5f+8,110);ImGui.SetNextItemWidth((c.Width*.5f-10)*c.Scale);
        if(ImGui.Combo("##region",ref region,regions,regions.Length)){browseAt=0;Invalidate();}
        c.Cursor(2,162);ImGui.SetNextItemWidth((c.Width-175)*c.Scale);
        if(ImGui.InputTextWithHint("##zones","Search territory, region or ID",ref zoneSearch,90)){browseAt=0;Invalidate();}
        if(c.Button("maps",GridView?"List":"Map gallery",c.Width-162,158,159,42,ObsidianIcon.Map))
        {GridView=!GridView;browseAt=0;Invalidate();}
        if(GridView){Gallery(c);return;}
        float y=220;
        c.Text($"{zones.Length:N0} territories",5,y,19,c.Width-10,Silver); y+=26;
        foreach(var z in zones.Skip(browseAt).Take(8))
        {
            c.Fill(0,y,c.Width,73,Panel,10);
            if(z.Id==browse)c.Edge(0,y,c.Width,73,Mint,10);
            c.Text(z.Name,16,y+22,22,c.Width-203,Ink,true);
            c.Text($"{z.Expansion} · {z.Region} · #{z.Id}",16,y+52,17,c.Width-190,Silver);
            c.Text(z.Tally.Label,c.Width-180,y+36,19,158,z.Tally.Known>0?Mint:Silver,align:1);
            if(c.Hit("zone"+z.Id,0,y,c.Width,73)){Browse(z.Id,z.Id==current);settings.Page=0;SaveSoon();}
            y+=81;
        }
        Pager(c,y,ref browseAt,zones.Length,8);End(c,y+58);
    }
    private void Gallery(ObsidianCanvas c)
    {
        float y=224;
        var heading=expansion==0?"All expansions":expansions[expansion];
        var summary=expansion==0?atlas.All:zones.Length==0?null:atlas.Expansion.GetValueOrDefault(zones[0].Version);
        c.Text($"{heading} · {summary?.Label??"Unverified"} overall · {zones.Length} territories shown",4,y,20,c.Width-8,Ink,true);
        c.Text("Known completions and missing objectives on each base map. Select to inspect all layers.",4,y+34,17,c.Width-8,Silver);
        y+=65;
        const int perPage=6;
        browseAt=Math.Clamp(browseAt,0,Math.Max(0,(zones.Length-1)/perPage*perPage));
        int cols=c.Width>=835?3:c.Width>=445?2:1;
        float cell=(c.Width-12*(cols-1))/cols,side=Math.Min(300,cell-16),height=side+101;
        int visible=Math.Min(perPage,zones.Length-browseAt);
        for(int i=0;i<visible;i++)
        {
            var z=zones[browseAt+i];
            float x=(i%cols)*(cell+12),top=y+(i/cols)*(height+12);
            var tile=c.At(x,top,cell,height);
            tile.Fill(0,0,cell,height,Panel,10);
            tile.Edge(0,0,cell,height,z.Id==browse?Mint:Rule,10);
            tile.Text(z.Name,12,23,20,cell-24,Ink,true);
            var map=tile.At((cell-side)/2,44,side,side);
            var area=atlas.Maps.GetValueOrDefault(z.Map);
            if(area==null || !Texture(map,area))map.Text(area==null?"No base map":"Coordinate view",5,side/2,17,side-10,Muted,align:.5f);
            if(area!=null)
            {
                foreach(var o in z.Entries)
                {
                    if(o.At is not {} point || point.Map!=area.Id || o.Reading is not (State.Missing or State.Complete))continue;
                    map.Dot(point.UV.X*side,point.UV.Y*side,3,Panel);
                    map.Dot(point.UV.X*side,point.UV.Y*side,2,Tint(o.Reading));
                }
            }
            tile.Text(z.Tally.Label,10,side+65,18,cell-20,z.Tally.Missing>0?Gold:Mint);
            if(z.Tally.Known>0)tile.Meter(11,side+86,cell-22,(float)z.Tally.Done/z.Tally.Known,Mint);
            if(tile.Hit("gallery"+z.Id,0,0,cell,height)){Browse(z.Id,z.Id==current);settings.Page=2;SaveSoon();}
        }
        y+=((visible+cols-1)/cols)*(height+12);
        Pager(c,y,ref browseAt,zones.Length,perPage);
        End(c,y+56);
    }

    private static bool Matches(Objective o,string q) => Match(o.Name,q)||Match(o.Caption,q)||Match(o.Details,q)||o.Item>0 && q==o.Item.ToString();
    private void Search(ObsidianCanvas c,Journal j)
    {
        Heading(c,"Objectives",allZones?"Across all indexed territories":Zone?.Name??"No zone selected",207);
        if(c.Button("range",allZones?"This zone":"All zones",c.Width-187,11,184,44,ObsidianIcon.Map))
        { allZones=!allZones;offset=0;Invalidate(); }
        c.Cursor(3,104);ImGui.SetNextItemWidth((c.Width-6)*c.Scale);
        if(ImGui.InputTextWithHint("##terms","Search names, items, requirements or objectives",ref query,101)) {offset=0;Invalidate();}
        c.Cursor(3,153);ImGui.SetNextItemWidth((c.Width*.5f-12)*c.Scale);
        if(ImGui.Combo("##layers",ref layer,Groups,Groups.Length)){offset=0;Invalidate();}
        c.Cursor(c.Width*.5f+9,153);ImGui.SetNextItemWidth((c.Width*.5f-12)*c.Scale);
        if(ImGui.Combo("##status",ref status,States,States.Length)){offset=0;Invalidate();}
        if(Rebuild("search",allZones?2600:1200))
        {
            IEnumerable<Objective> source=allZones?atlas.ByKey.Values:Zone?.Entries??[];
            rows=source.Where(o=>(layer==0 || (int)o.Layer==layer-1) && (status==0 || (status==7?j.Pins.Contains(o.Key):States[status]==atlas.Status(o,j).ToString()))
                && (query.Length==0||Matches(o,query))).ToArray();
        }
        Rows(c,j,rows,211);
    }
    private void Rows(ObsidianCanvas c,Journal j,Objective[] list,float y)
    {
        offset=Math.Clamp(offset,0,Math.Max(0,(list.Length-1)/8*8));
        c.Text($"{list.Length:N0} results · Select a row for details",5,y+12,18,c.Width-10,Silver);y+=43;
        foreach(var o in list.Skip(offset).Take(8))
        {
            var s=atlas.Status(o,j);
            c.Fill(0,y,c.Width,70,Panel,9);
            c.Text(o.Name,16,y+20,20,c.Width-215,Ink,true);
            string location=atlas.Zones[o.Zone].Name+(o.At!=null?$" · {o.At.Coords}":"");
            c.Text(o.Caption+" · "+location,16,y+49,17,c.Width-86,Silver);
            c.Text(s.ToString(),c.Width-190,y+21,16,121,Tint(s),true,1);
            if(c.Hit(o.Key,0,y,c.Width-59,70))Select(o);
            c.Icon(ObsidianIcon.Star,c.Width-30,y+34,24,j.Pins.Contains(o.Key)?Gold:Muted);
            if(c.Hit("pin"+o.Key,c.Width-56,y+6,49,56))Pin(j,o);
            y+=77;
        }
        Pager(c,y,ref offset,list.Length,8);End(c,y+65);
    }
    private void Pins(ObsidianCanvas c,Journal j)
    {
        Heading(c,"Pinned objectives","Pins and review notes are saved separately per character.");
        if(c.Button("overlay",j.Overlay?"Hide tracker":"Show tracker",3,113,182,45,ObsidianIcon.List,Mint)){j.Overlay=!j.Overlay;Changed();}
        if(c.Button("lock",j.Locked?"Unlock":"Lock",201,113,129,45,ObsidianIcon.Gear))
        {j.Locked=!j.Locked;Changed(j.Locked?"Tracker locked. Unlock here to move or edit.":"Tracker unlocked.");}
        if(Rebuild("pins")) rows=Pinned(j).ToArray();
        int unavailable=j.Pins.Count-rows.Length;
        if(unavailable>0)c.Text($"{unavailable} pins awaiting map sources",350,135,17,c.Width-356,Gold);
        Rows(c,j,rows,185);
    }
    private void Together(ObsidianCanvas c,Journal j)
    {
        Heading(c,"Together","Match missing unlocks with the selected online friend in Sentinel Duo.");
        var b=Card(c,111,194,"Shared discoveries",ObsidianIcon.Layers);
        b.Toggle(b.Width-73,29,j.Duo);
        if(b.Hit("enable",b.Width-90,5,86,48)){j.Duo=!j.Duo;LoadShared();Changed();}
        b.Text("Read the intersection of permitted, verified missing collections from Duo.",18,91,19,b.Width-36,Silver);
        b.Text(!j.Duo?"Disabled for this character":shared==null?"No shared reading. Check permissions and connection in Duo.":$"{shared.Count} shared categories · No player names or history saved.",18,144,20,b.Width-36,j.Duo&&shared!=null?Mint:Gold);
        if(Rebuild("duo"))rows=j.Duo && shared!=null?atlas.Measured.Where(o=>o.IsShared(shared)).ToArray():[];
        Rows(c,j,rows,329);
    }
    private long pluginCheck;
    private HashSet<string>? installed,loaded;
    private void Plugins(ObsidianCanvas c)
    {
        Heading(c,"Plugins","All integrations are optional. Exploration and progress checks work independently.");
        if(Environment.TickCount64>=pluginCheck)
        {
            pluginCheck=Environment.TickCount64+2500;
            try
            {
                var entries=ipc?.InstalledPlugins.ToArray();
                installed=entries?.Select(p=>p.InternalName).ToHashSet(StringComparer.OrdinalIgnoreCase);
                loaded=entries?.Where(p=>p.IsLoaded).Select(p=>p.InternalName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            }
            catch {installed=loaded=null;}
        }
        if(c.Button("mtr-copy","Copy Puni.sh repo",6,109,225,42,color:Mint))
            ImGui.SetClipboardText(SentinelCore.Navigation.MtrNavigation.Repository);
        if(c.Button("mtr-test","Test MTR",243,109,152,42))nav?.Refresh();
        c.Cursor(0,163);
        void Row(string id,string hint)
        {
            bool on=loaded?.Contains(id)==true;
            SentinelStatusCard.DrawPlugin(id,id.Replace("Sentinel","Sentinel "),installed==null?"UNKNOWN":on?"LOADED":installed.Contains(id)?"INACTIVE":"MISSING",
                on,required:false,scale:c.Scale,description:hint);
        }
        Row("SentinelDuo","Compare mutual gaps only while connected and permitted.");
        Row("SentinelExchange","Load local vendor offers from the selected map. Review costs in Exchange.");
        Row("SentinelWorkshop","Add material drops and search crafting recipes.");
        Row("SentinelGlamour","Find outfits containing the selected piece.");
        Row("SentinelInventory","Look up storage for a route item.");
        Row("SentinelGoals","Match planned materials and open achievement roadmaps.");
        Row("SentinelLeves","Match shared levequest needs when provided.");
        Row("SentinelAzure","Review acquisition methods for Blue Magic stops.");
        Row("MappingTheRealm",$"Puni.sh · MTR 2.0+ · optional previews only. {nav?.Version} · IPC {nav?.ApiVersion} · {nav?.Status} {nav?.Error}");
        float y=(ImGui.GetCursorScreenPos().Y-c.Origin.Y)/c.Scale+24;
        c.Text(atlas.Unavailable.Count>0?"Unavailable layers · "+string.Join(", ",atlas.Unavailable):"Map markers require a known position. Missing coordinates are never guessed.",
            4,y,18,c.Width-8,atlas.Unavailable.Count==0?Silver:Gold);
        End(c,y+42);
    }
}
