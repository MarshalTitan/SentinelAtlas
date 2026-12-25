using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using SentinelCore.UI;
using static SentinelCore.UI.Obsidian;

namespace SentinelAtlas;

public sealed class Settings : SentinelPreferences
{
    public bool RoutePage {get;set;}
    public Dictionary<string, Journal> Characters { get; set; } = [];
    internal Journal Open(ulong id)
    {
        ArgumentOutOfRangeException.ThrowIfZero(id);
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"SentinelAtlas/{id:X16}")));
        if (!Characters.TryGetValue(key,out var j) || j==null) Characters[key]=j=new();
        j.Speed=Math.Clamp(j.Speed,1,30);
        j.Delay=Math.Clamp(j.Delay,0,300);
        j.Routes=(j.Routes??[]).Where(p=>p.Key.Length is >0 and <=40 && !p.Key.Any(char.IsControl) &&
            p.Value is {Count:>0 and <=48} && p.Value.All(x=>x is {Length:>0 and <=48}))
            .Take(16).ToDictionary(p=>p.Key,p=>p.Value);
        return j;
    }
}

public sealed class Plugin : IDalamudPlugin
{
    private readonly Feature feature;
    private readonly SentinelHost host;
    private readonly Action? unregister;
    public Plugin(IDalamudPluginInterface pi, ICommandManager commands, IFramework framework,
        IClientState client, IPlayerState player, IDataManager data, IGameGui gui, IUnlockState unlock,
        ITextureProvider texture, ICondition condition, IObjectTable objects, IFateTable fates)
    {
        var settings=pi.GetPluginConfig() as Settings ?? new();
        feature = new(settings,()=>pi.SavePluginConfig(settings),framework,client,player,pi,data,gui,unlock,texture,condition,objects,fates);
        try
        {
            host = new SentinelHost(pi, commands, "SentinelAtlas", "Sentinel Atlas", "/satlas",
                settings, feature.SaveSoon, feature.Pages, feature.Draw, feature.ExtraDraw, feature.Command, feature.Summary);
            feature.Fonts=host.Fonts;
            feature.ConnectPlanning(pi,commands,host.Reveal);
        }
        catch { feature.Dispose(); throw; }
        try
        {
            var gate=pi.GetIpcProvider<string,bool>("Sentinel.SentinelAtlas.Locate.v1");
            gate.RegisterFunc(query=>framework.IsInFrameworkUpdateThread && feature.Locate(query)
                && commands.ProcessCommand("/satlas open"));
            unregister=gate.UnregisterFunc;
        }
        catch { /* No IPC when the optional channel is occupied. */ }
    }
    public void Dispose()
    {
        try { unregister?.Invoke(); }
        finally { try { host.Dispose(); } finally { feature.Dispose(); } }
    }
}

internal sealed partial class Feature : IDisposable
{
    private readonly Settings settings;
    private readonly Action save;
    private readonly IFramework? framework;
    private readonly IClientState? client;
    private readonly IPlayerState? player;
    private readonly IDalamudPluginInterface? ipc;
    private readonly ITextureProvider? textures;
    private readonly IDataManager? data;
    private readonly IGameGui? gui;
    private readonly IUnlockState? unlock;
    private readonly ICondition? condition;
    private readonly IObjectTable? objects;
    private readonly CancellationTokenSource shutdown=new();
    private Task<World>? loading;
    private ObsidianArtwork art;
    internal ObsidianFonts? Fonts {get;set;}
    private ulong character;
    private long saveAt,tickAt,noticeUntil;
    private bool saveFailed,disposed;
    private string notice="",summary="Waiting for character";
    internal Journal? Book { get; private set; }
    internal Func<DateTimeOffset> Clock = () => DateTimeOffset.UtcNow;

    internal Feature(Settings options, Action persist, IFramework? framework=null,IClientState? client=null,IPlayerState? player=null,
        IDalamudPluginInterface? pi=null,IDataManager? data=null,IGameGui? gui=null,IUnlockState? unlock=null,ITextureProvider? texture=null,
        ICondition? condition=null,IObjectTable? objects=null, IFateTable? fates=null)
    {
        settings=options;save=persist;this.framework=framework;this.client=client;this.player=player;ipc=pi;this.data=data;
        this.gui=gui;this.unlock=unlock;textures=texture;this.condition=condition;this.objects=objects;this.fates=fates;
        if(!settings.RoutePage){if(settings.Page==7)settings.Page=8;settings.RoutePage=true;SaveSoon();}
        art=texture==null ? new(static()=>default):new(texture,Path.Combine(pi?.AssemblyLocation?.DirectoryName??"", "Assets","Zones","manifest.json"));
        if(pi!=null) nav=new(pi,"SentinelAtlas",()=>client?.TerritoryType??0,()=>objects?.LocalPlayer?.Position,previewOnly:true);
        if(client!=null){client.Logout+=Logout;client.TerritoryChanged+=Travel;}
        if(framework!=null) framework.Update+=Update;
    }

    internal void SelectCharacter(ulong id)
    {
        if(id==character)return;
        Flush();character=id;
        Book=id==0?null:settings.Open(id);
        notice="";tickAt=0;
        ForgetTrip();ClearRoute();markers=[];atlas.Clear();offerPage.Clear();
        selected=null;shared=null;query=mapQuery=pendingQuery="";
        pins.Clear();overlayFirst=true;overlayRefreshAt=0;
        scan=localScan=offset=browseAt=expansion=region=status=layer=0;
        expansions=["All expansions"];regions=["All regions"];
        current=0;currentMap=0;here=null;rows=[];zones=[];recommended=[];layerStats=[];zoneSearch="";allZones=false;groupedZone=0;nextGroups=0;
        browse=mapId=0;nextScan=localAt=0;follow=true;
        lastRead=0;Invalidate(); Refresh();
    }
    private void Logout(int type,int code)=>SelectCharacter(0);
    private ulong Current=>client?.IsLoggedIn==true && player?.IsLoaded==true ? player.ContentId:0;
    private bool Live=>!disposed && character!=0 && character==Current;
    private bool Ready=>Live && client?.IsPvP==false && condition?[ConditionFlag.BetweenAreas]!=true &&
        condition?[ConditionFlag.BetweenAreas51]!=true && objects?.LocalPlayer!=null;
    private void Update(IFramework sender)
    {
        if(disposed)return;
        long now=Environment.TickCount64;
        nav?.Tick();
        var id=Current;
        if(id!=character)SelectCharacter(id);
        if(saveAt!=0 && now>=saveAt) Flush();
        if(Book is not {} book) return;
        if(loading is { IsCompleted:true } task)
        {
            if(task.IsCompletedSuccessfully) Install(task.Result);
            else { _ = task.Exception; failed=true; }
            loading=null;
        }
        if(!Ready) { if(destination!=null)ClearRoute(); if(mutualTrip)ForgetTrip(); if(shared!=null)Invalidate();shared=null;here=null;return; }
        if(now>=tickAt)
        {
            tickAt=now+1000;
            if(client!.TerritoryType!=current) Travel(client.TerritoryType);
            if(client.MapId!=currentMap && client.MapId!=0)
            {
                currentMap=client.MapId;
                if(follow && Zone?.Maps.Contains(currentMap)==true){ mapId=currentMap;Invalidate(); }
            }
            var p=objects!.LocalPlayer!.Position;
            here=atlas.Maps.GetValueOrDefault(currentMap)?.FromWorld(p.X,p.Z);
            if((book.Overlay || now<lastRead+2500) && atlas.Zones.Count>0) ReadFates();
            if(book.Duo && (settings.Page is 5 or 7) && now<lastRead+2500) LoadShared();
            else if(shared!=null) { shared=null;Invalidate(); }
            if(lastPage=="dashboard")refreshView=0;
            Refresh();
        }
        RouteUpdate(book);
        if(book.Overlay)BeginLoad();
        if (now<lastRead+3000 || book.Overlay || now<requestedByHub) Sample(book,now);
    }
    private void BeginLoad()
    {
        if(loading!=null || failed || data==null || atlas.Zones.Count!=0) return;
        var token=shutdown.Token;
        loading=Task.Run(()=>new Index(data,token).Build(),token);
    }
    private void Refresh()=>Volatile.Write(ref summary,Book==null?"Waiting for character":Zone is {} zone?
        $"{Clean(zone.Name)}\n{(zone.Tally.Known==0?"Checking unlocks":$"{zone.Tally.Missing} missing")} · {Book.Pins.Count} pinned":"Open Atlas to load territories");
    public string Summary()=>Volatile.Read(ref summary);
    public void SaveSoon(){ if(saveAt==0)saveAt=Environment.TickCount64+500; }
    private void Flush()
    {
        if(saveAt==0)return;
        try{save();saveAt=0;saveFailed=false;}
        catch{saveAt=Environment.TickCount64+7000;saveFailed=true;}
    }
    private void Changed(string note="")
    {
        Invalidate();Refresh();SaveSoon();
        if(note.Length>0)Tell(note);
    }
    private void Tell(string message){notice=message;noticeUntil=Environment.TickCount64+4500;}
    public void Dispose()
    {
        if(disposed)return;
        disposed=true;
        if(framework!=null)framework.Update-=Update;
        if(pi!=null) nav=new(pi,"SentinelAtlas",()=>client?.TerritoryType??0,()=>objects?.LocalPlayer?.Position,previewOnly:true);
        if(client!=null){client.Logout-=Logout;client.TerritoryChanged-=Travel;}
        planning?.Dispose();ClearRoute();nav?.Dispose();shutdown.Cancel();
        try { loading?.GetAwaiter().GetResult(); } catch { }
        shutdown.Dispose();
        Flush();
    }
    public void Draw(int page, ObsidianCanvas c)
    {
        if (Book == null || (player != null && !Live))
        {
            c.Text("Waiting for character", 4, 38, 34, c.Width - 8, Ink, true);
            c.Text("Log in to open this character’s records.", 4, 90, 22, c.Width - 8, Silver);
            End(c, 148);
            return;
        }
        if (saveFailed || (notice.Length > 0 && Environment.TickCount64 < noticeUntil))
        {
            c.Text(saveFailed ? "Save failed. Retrying shortly." : notice, 5, 21, 21, c.Width - 10, saveFailed ? Danger : Mint);
            c = c.At(0, 44, c.Width, c.Height - 44);
        }
        ImGui.PushID(character.GetHashCode());
        try { lastRead=Environment.TickCount64;BeginLoad();Page(page,c,Book); }
        finally { ImGui.PopID(); }
    }

    private static void End(ObsidianCanvas c, float y) => c.At(0, 0, c.Width, y + 12).Finish();
    private static void Heading(ObsidianCanvas c, string title, string subtitle, float reserved = 0)
    {
        c.Text(title, 4, 32, 34, c.Width - reserved - 10, Ink, true);
        c.Text(subtitle, 5, 77, 20, c.Width - 10, Silver);
    }
    private static void Metric(ObsidianCanvas c, float y, int i, string label, string value, uint color = Mint)
    {
        float w = (c.Width - 24) / 3, x = i * (w + 12);
        c.Fill(x, y, w, 105, Panel, 12);
        c.Edge(x, y, w, 105, Rule, 12);
        c.Text(label, x + 17, y + 28, 18, w - 34, Silver);
        c.Text(value, x + 17, y + 70, 31, w - 34, color, true);
    }
    private static ObsidianCanvas Card(ObsidianCanvas c, float y, float h, string title, ObsidianIcon icon)
    {
        var box = c.At(0, y, c.Width, h);
        box.Card(title, icon);
        return box;
    }
    private static void Field(ObsidianCanvas c, float y, string title, Action editor)
    {
        var w = Math.Min(260, c.Width * .36f);
        c.Text(title, 18, y + 21, 20, w - 25, Silver);
        c.Cursor(w, y + Math.Max(1, (42 - ImGui.GetFrameHeight() / c.Scale) / 2));
        ImGui.SetNextItemWidth((c.Width - w - 18) * c.Scale);
        ImGui.PushID(title);
        try { editor(); } finally { ImGui.PopID(); }
    }
    private static string Clean(string s, int limit = 64) =>
        string.Concat(s.Trim().Where(c => !char.IsControl(c))).Replace("##", "＃＃") is var v && v.Length > limit ?
        v[..(char.IsHighSurrogate(v[limit - 1]) ? limit - 1 : limit)] : v;
    private static void Line(ObsidianCanvas c, float y, string label, string value, uint tint = Mint)
    {
        float mid = c.Width * .49f;
        c.Text(label, 20, y, 21, mid - 24);
        c.Text(value, mid, y, 21, c.Width - mid - 19, tint, align: 1);
    }
    private static void Pager(ObsidianCanvas c, float y, ref int offset, int n, int size)
    {
        offset = Math.Clamp(offset, 0, Math.Max(0, (n - 1) / size * size));
        if (n <= size) return;
        if (offset > 0 && c.Button("prev", "Previous", 0, y, 138, 43)) offset -= size;
        c.Text($"{offset + 1}–{Math.Min(n, offset + size)} of {n}", 145, y + 21, 20, c.Width - 290, Silver, align: .5f);
        if (offset + size < n && c.Button("next", "Next", c.Width - 138, y, 138, 43)) offset += size;
    }
}
