using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;
using SentinelCore.UI;
using static SentinelCore.UI.Obsidian;

namespace SentinelAtlas;

internal sealed partial class Feature
{
    private sealed class MapImage
    {
        internal ISharedImmediateTexture? Texture;
        internal long Retry;
    }
    // Shared handles only. Never retain a native wrap after drawing a frame.
    private readonly Dictionary<uint,MapImage> pictures=[];

    private Objective[] markers=[];
    // Only native preview calls are exposed here. Core preview mode also refuses
    // movement, control registration and navigation leases for this instance.
    private readonly SentinelCore.Navigation.MtrNavigation? nav;
    private CancellationTokenSource? routing;
    private Task<List<Vector3>>? path;
    private Task<string>? simulation;
    private Objective? destination;
    private Vector3 routeStart,routeEnd;
    private uint routeZone,routeMap;
    private bool flight;
    private string routeInfo="";
    private readonly List<Vector2> line=[];
    private void ClearRoute()
    {
        routing?.Cancel();routing?.Dispose();routing=null;
        path=null;simulation=null;destination=null;line.Clear();routeInfo="";
    }

    private void Route(Objective target,bool fly=false)
    {
        if(!Ready || target.At is not {} at || target.Zone==0 || objects?.LocalPlayer==null ||
           client?.TerritoryType!=current || client.MapId!=currentMap)
        { Tell("Wait for your map and position to load.");return; }
        if(nav==null || !nav.Compatible) { Tell(nav?.Status??"Preview status unavailable. Check MappingTheRealm on the Plugins page.");return; }
        bool local=target.Zone==current;
        if(local && at.Map!=currentMap) { Tell("Switch to this marker’s map layer to preview a path.");return; }
        if(fly && !nav.CanFly || local && !nav.IsReady || nav.Busy) { Tell(nav.Status);return; }
        if(!local && at.Elevation==null) { Tell("This marker has no verified elevation for a travel estimate.");return; }
        ClearRoute();
        try
        {
            routeStart=objects.LocalPlayer.Position;
            routeMap=currentMap;routeZone=current;
            destination=target;
            flight=fly;
            routing=new(TimeSpan.FromSeconds(18));
            if(!local)
            {
                routeInfo="Simulating travel · preview only";
                simulation=nav.Simulate(target.Zone,new(at.World.X,at.Elevation!.Value,at.World.Y),routing.Token);
                ObserveFailure(simulation);
                return;
            }
            var projected=nav.Floor(new(at.World.X,at.Elevation is {} h?h+4:routeStart.Y+80,at.World.Y),false,6);
            if(projected is not {} floor || !float.IsFinite(floor.Y) ||
               !(Vector2.Distance(at.World,new(floor.X,floor.Z))<=6) ||
               at.Elevation is {} elevation && Math.Abs(elevation-floor.Y)>6)
            { ClearRoute();Tell("No matching floor verified. Check marker elevation.");return; }
            if(fly && nav.Landable(floor)==false)
            { ClearRoute();Tell("No verified landing here. Try the walking preview.");return; }
            routeEnd=floor;
            routeInfo="Checking the path · preview only";
            path=nav.Calculate(routeStart,floor,fly,routing.Token);
            ObserveFailure(path);
        }
        catch{ClearRoute();Tell("Route preview unavailable. "+nav.Status);}
    }

    private static void ObserveFailure(Task task) =>
        _=task.ContinueWith(t=>{_=t.Exception;},CancellationToken.None,TaskContinuationOptions.OnlyOnFaulted,TaskScheduler.Default);

    // MTR 2.0 TravelHost.Simulation returns a JSON plan and estimated costs.
    // Display only bounded numeric fields. Never execute or persist its steps.
    internal static string TripSummary(string? json)
    {
        const string unknown="Travel estimate unavailable.";
        if(json is not {Length:>0 and <=262144})return unknown;
        try
        {
            using var doc=System.Text.Json.JsonDocument.Parse(json);
            var root=doc.RootElement;
            if(root.ValueKind!=System.Text.Json.JsonValueKind.Object || !root.TryGetProperty("Status",out var status))return unknown;
            if(status.GetString()=="NoRoute")return "No route with current unlocks, policy and navigation data.";
            if(status.GetString()!="Route" || !root.TryGetProperty("Steps",out var steps) ||
               steps.GetArrayLength() is <1 or >512 || !root.TryGetProperty("EstimatedSeconds",out var time) ||
               !time.TryGetDouble(out var seconds) || !(seconds is >=0 and <=86400) ||
               !root.TryGetProperty("Gil",out var fare) || !fare.TryGetUInt32(out uint gil))return unknown;
            return $"Travel preview · {steps.GetArrayLength()} legs · ~{seconds:F0} s · ~{gil:N0} gil";
        }
        catch(Exception e) when(e is System.Text.Json.JsonException or InvalidOperationException) {return unknown;}
    }

    internal static float? PreviewLength(Vector3 start,Vector3 end,IReadOnlyList<Vector3>? steps)
    {
        if(steps is not {Count:>0 and <=2048} || !(Vector3.DistanceSquared(steps[^1],end)<=9))return null;
        float distance=0;
        foreach(var p in steps)
        {
            distance+=Vector3.Distance(start,p);
            start=p;
        }
        return distance is >=0 and <=20000 ? distance : null;
    }

    private void RouteResult()
    {
        if(destination==null)return;
        if(!Ready || destination!=selected || destination.At?.Map!=mapId || client?.TerritoryType!=routeZone ||
           client.MapId!=routeMap || nav?.Compatible!=true || !atlas.Maps.TryGetValue(mapId,out var map))
        {ClearRoute();return;}
        if(routing==null)return;
        if(routing.IsCancellationRequested) {ClearRoute(); Tell("Preview timed out. Try again when MTR is ready.");return;}
        if(simulation!=null)
        {
            if(!simulation.IsCompleted)return;
            routeInfo=TripSummary(simulation.IsCompletedSuccessfully ? simulation.Result : null);
        }
        else if(path!=null)
        {
            if(!path.IsCompleted)return;
            routeInfo="No complete path verified. Check map layer and access.";
            if(path.IsCompletedSuccessfully && PreviewLength(routeStart,routeEnd,path.Result) is {} yards &&
               map.FromWorld(routeStart.X,routeStart.Z) is {} origin)
            {
                line.Add(origin.UV);
                foreach(var p in path.Result)
                {
                    if(map.FromWorld(p.X,p.Z) is not {} spot){line.Clear();break;}
                    line.Add(spot.UV);
                }
                if(line.Count>=2)
                {
                    int speed=Math.Clamp(Book?.Speed??6,1,30);
                    routeInfo=$"{(flight?"Flight":"Walking")} preview · {yards:F0} yalms · ~{yards/speed:F0} s at {speed} y/s";
                }
            }
        }
        simulation=null;path=null;
        routing.Dispose();routing=null;
    }
    private void MapView(ObsidianCanvas c,Journal j,Zone z)
    {
        Heading(c,z.Name,"Choose a map marker or an objective below. Select overlapping markers again to cycle.",318);
        if(c.Button("switch","World",c.Width-310,8,134,44,ObsidianIcon.Layers)){settings.Page=1;SaveSoon();}
        if(c.Button("optional","Sources",c.Width-166,8,162,44,ObsidianIcon.Plus,Mint,"Load Workshop drops and Exchange offers for this area."))Sources(z);
        float y=106;
        if(z.Maps.Count>1)
        {
            c.Cursor(3,y);ImGui.SetNextItemWidth((c.Width-6)*c.Scale);
            if(ImGui.BeginCombo("##maps",atlas.Maps.GetValueOrDefault(mapId)?.Name??"Choose map"))
            {
                try
                {
                    foreach(var id in z.Maps)
                        if(ImGui.Selectable(atlas.Maps[id].Name+"##"+id,id==mapId))
                        { ClearRoute(); mapId=id; selected=null; offset=0; Invalidate(); }
                }
                finally{ImGui.EndCombo();}
            }
            y+=51;
        }
        bool wide=c.Width>=734;
        float side=wide?Math.Min(270,c.Width*.33f):c.Width;
        float size=wide?Math.Min(c.Width-side-14,710):Math.Min(c.Width,520);
        var map=c.At(wide?(c.Width-side-14-size)/2:(c.Width-size)/2,y,size,size);
        if(wide)Filters(c.At(c.Width-side,y,side,Math.Max(452,size)),j,false);
        else Filters(c.At(0,y+size+12,c.Width,310),j,true);
        if(Rebuild("map"))
        {
            rows=z.Entries.Where(o=>atlas.Visible(o,j) && (o.At==null || o.At.Map==mapId) && (mapQuery.Length==0||Matches(o,mapQuery)))
                .OrderBy(o=>o.Reading!=State.Missing).ThenByDescending(o=>j.Pins.Contains(o.Key)).ThenBy(o=>o.Name).ToArray();
            markers=rows.Where(o=>o.At!=null).ToArray();
        }
        if(atlas.Maps.TryGetValue(mapId,out var area))
            Chart(map,area,j);
        else
        {
            map.Fill(0,0,size,size,Panel,12);
            map.Text("No indexed map",8,size/2,22,size-16,Silver,true,.5f);
        }
        y+=wide?Math.Max(452,size)+16:size+334;
        if(selected is {} o && o.Zone==z.Id)
        {
            var view=Details(c.At(0,y,c.Width,500),j,o);
            y+=view+15;
        }
        c.Cursor(2,y);ImGui.SetNextItemWidth((c.Width-4)*c.Scale);
        if(ImGui.InputTextWithHint("##mapfind","Filter landmarks, sources and rewards",ref mapQuery,100)){offset=0;Invalidate();}
        Rows(c,j,rows,y+54);
    }
    private void Filters(ObsidianCanvas b, Journal j,bool narrow)
    {
        b.Card("Layers",ObsidianIcon.Layers);
        if(b.Button("clear","All",b.Width-80,12,68,38))
        { j.OnlyPins=j.HideDone=j.HidePending=false;j.HiddenLayers=0;offset=0;mapQuery="";Changed(); }
        for(int i=0;i<Layers.Length+3;i++)
        {
            int n=narrow?2:1;
            float x=(i%n)*b.Width/n;
            float y=80+i/n*(b.Height-72)/((Layers.Length+3)/n);
            float width=b.Width/n;
            string name=i switch { 0=>"Complete",1=>"Missing / other",2=>"Pinned only",_=>Layers[i-3] };
            bool on=i switch {0=>!j.HideDone,1=>!j.HidePending,2=>j.OnlyPins,_=>(j.HiddenLayers&(1<<(i-3)))==0};
            b.Text(name,x+11,y,16,width-61,on?Ink:Muted);
            b.Toggle(x+width-45,y,on,34,18);
            if(b.Hit("layer"+i,x+4,y-13,width-8,26))
            {
                switch(i)
                {
                    case 0: j.HideDone=!j.HideDone;break;
                    case 1: j.HidePending=!j.HidePending;break;
                    case 2: j.OnlyPins=!j.OnlyPins;break;
                    default:j.HiddenLayers^=1<<(i-3);break;
                }
                offset=0;Changed();
            }
        }
    }
    private bool Texture(ObsidianCanvas map,Area area)
    {
        if(textures==null || area.Texture.Length==0)return false;
        long now=Environment.TickCount64;
        if(!pictures.TryGetValue(area.Id,out var image))
        {
            if(pictures.Count>=8)pictures.Remove(pictures.First().Key);
            pictures[area.Id]=image=new();
        }
        if(image.Retry>now)return false;
        try
        {
            image.Texture??=textures.GetFromGame(area.Texture);
            if(image.Texture.TryGetWrap(out var tex,out var error))
            {
                map.Draw.AddImageRounded(tex.Handle,map.Origin,map.Point(map.Width,map.Height),Vector2.Zero,Vector2.One,
                    Paint(0xd6d9cd),11*map.Scale);
                return true;
            }
            if(error!=null)image.Retry=now+30000;
        }
        catch {image.Retry=now+30000;}
        return false;
    }
    private void Chart(ObsidianCanvas map,Area area,Journal j)
    {
        var s=map.Width;
        map.Fill(0,0,s,s,Panel,12);
        bool loaded=Texture(map,area);
        if(!loaded)
        {
            for(int i=1;i<10;i++)
            {
                float u=i*s/10;
                map.Line(u,0,u,s,Rule,1);
                map.Line(0,u,s,u,Rule,1);
            }
            map.Text("Coordinate grid",12,s-19,16,s-24,Silver);
        }
        map.Edge(0,0,s,s,Rule,12);
        if(!mutualTrip)
        foreach(var leg in trip)
        {
            if(leg.Target.Zone!=browse || leg.Target.At is not {} end || end.Map!=area.Id)continue;
            var b=end.UV*s;
            if(leg.From is {} start && start.Map==area.Id)
            {
                var a=start.UV*s;
                map.Line(a.X,a.Y,b.X,b.Y,Gold,2);
            }
            map.Circle(b.X,b.Y,8,Gold,2);
        }
        RouteResult();
        for(int i=1;i<line.Count;i++)
            map.Line(s*line[i-1].X,s*line[i-1].Y,s*line[i].X,s*line[i].Y,Blue,3);
        var mouse=(ImGui.GetMousePos()-map.Origin)/map.Scale;
        bool foundSelected=false;
        bool hovered=ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(map.Origin,map.Point(s,s));
        Objective? first=null,next=null;
        int stack=0;
        foreach(var o in markers)
        {
            var point=o.At!.UV*s;
            var color=j.Pins.Contains(o.Key)?Gold:o.Reading switch { State.Complete=>Mint,State.Missing=>Gold,State.Reference=>Blue,_=>Silver};
            map.Dot(point.X,point.Y,6,Panel);
            map.Dot(point.X,point.Y,3.8f,color);
            if(hovered && Vector2.DistanceSquared(mouse,point)<=121)
            {
                stack++; first??=o;
                if(next==null && foundSelected)next=o;
                if(o==selected)foundSelected=true;
            }
        }
        var focus=foundSelected?selected:first;

        if (focus!=null) ImGui.SetTooltip($"{focus.Name} · {focus.Caption}\n{focus.At!.Coords}"+(stack>1?$" · {stack} nearby":""));
        if (map.Hit("mapMarkers",0,0,s,s) && first!=null) { selected=next??first; offset=0; }
        if(selected?.At is {} sel && sel.Map==area.Id)
        {
            var point=sel.UV*s;
            map.Circle(point.X,point.Y,11,Panel,5);
            map.Circle(point.X,point.Y,11,Mint,2);
        }
        if(current==browse && here?.Map==area.Id)
        {
            var p=here.UV*s;
            map.Dot(p.X,p.Y,8,Panel);
            map.Dot(p.X,p.Y,6,Ink);
            map.Dot(p.X,p.Y,4,Mint);
        }
    }

    private float Details(ObsidianCanvas c,Journal j,Objective o)
    {
        var state=atlas.Status(o,j);
        var t=atlas.NearestAetheryte(o);
        bool extra=o.Item>0, rank=o.Type==Entry.Rank;
        bool review=!o.Measured && !rank && o.At!=null && current==o.Zone;
        var h=265+(extra||rank?59:0)+(review?59:0);
        var b=Card(c,0,h+(o.At!=null?84:0),o.Name,ObsidianIcon.Target);
        b.Text(o.Caption+" · "+state+" · "+(o.At?.Coords??"No fixed marker"),15,86,19,c.Width-30,Tint(state),true);
        b.Text(o.Details,15,120,19,c.Width-30,Ink);
        b.Text(t==null?"No verified nearby aetheryte":$"Nearest attuned · {t.Name} · {t.At!.Dist(o.At):F0} yalms",15,158,18,c.Width-30,Silver);
        float w=(c.Width-50)/3;
        if(b.Button("pin",j.Pins.Contains(o.Key)?"Unpin":"Pin",12,192,w,45,ObsidianIcon.Star,Gold))Pin(j,o);
        if(o.At!=null && b.Button("open","Map + flag",w+24,192,w,45,color:Mint))Open(o);
        if((o.At==null || current!=o.Zone) && !o.Measured && !rank && b.Button("check",state==State.Reviewed?"Undo":"Reviewed",2*w+36,192,w,45))
        { if(!j.Reviewed.Remove(o.Key))j.Reviewed.Add(o.Key);Changed(); }
        if(review && b.Button("checked",state==State.Reviewed?"Undo review":"Mark reviewed",12,h-70,184,43))
        { if(!j.Reviewed.Remove(o.Key))j.Reviewed.Add(o.Key);Changed(); }
        if(extra)
        {
            if(b.Button("offer","Exchange",12,250,w,44))Lookup("Exchange",o.Item);
            if(b.Button("recipe","Workshop",w+24,250,w,44))Lookup("Workshop",o.Item);
            if(b.Button("glamour","Glamour",2*w+36,250,w,44))Lookup("Glamour",o.Item);
        }
        if(rank)
        {
            int n=j.SharedRanks.GetValueOrDefault(o.Zone);
            b.Text(Zone?.Shared?.Label??(n==0?"Manual rank · unknown":$"Manual rank · {n} / {Zone!.MaxRank}"),15,275,19,c.Width-220,Silver);
            if(Zone?.Shared==null && b.Button("rank","Change rank",c.Width-189,250,173,45))
            {n=(n+1)%(Zone!.MaxRank+1);j.SharedRanks[o.Zone]=n;Changed();}
        }
        if(o.At!=null)
        {
            bool local=current==o.Zone;
            if(b.Button("route",local?"Preview walk":"Preview travel",12,h-8,w+24,40,
                hint:"MappingTheRealm preview only. Your character stays under manual control.")) Route(o);
            if(local && nav?.CanFly==true && b.Button("air","Preview flight",w+48,h-8,w+24,40))Route(o,true);
            if(destination!=null && b.Button("cancel-route","Clear",2*w+84,h-8,w-48,40)) ClearRoute();
            b.Text(destination==o ? routeInfo : "Optional MTR preview only · no movement",15,h+56,17,c.Width-30,Silver);
            h+=84;
        }
        return h;
    }
}
