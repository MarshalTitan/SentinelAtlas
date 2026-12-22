using System.Numerics;

namespace SentinelAtlas;

public sealed class Journal
{
    public Dictionary<string,List<string>> Routes {get;set;}=[];
    public int Speed {get;set;}=6;
    public int Delay {get;set;}=20;
    public HashSet<string> Pins { get; set; } = [];
    public HashSet<string> Reviewed { get; set; } = [];
    public List<Unlock> Discoveries { get; set; } = [];
    public bool Overlay { get; set; }
    public bool Locked { get; set; }
    public bool OverlayMinimized { get; set; }
    public float X { get; set; } = 54;
    public float Y { get; set; } = 140;
    public float? OverlayOpacity { get; set; }
    public float OverlayWidth { get; set; } = 440;
    public float OverlayHeight { get; set; } = 244;
    public bool Duo { get; set; }
    public int HiddenLayers { get; set; }
    public bool HideDone { get; set; }
    public bool HidePending { get; set; }
    public bool OnlyPins { get; set; }
    public Dictionary<uint,int> SharedRanks { get; set; } = [];
}
public sealed record Unlock(string Key,DateTimeOffset At);
internal enum Layer { Flight, Quests, Sights, Gathering, Fishing, Hunts, Merchants, Collectibles, Achievements, Monsters, Events }
internal readonly record struct SharedFate(int Rank,int Max,int Progress,int Required)
{
    internal bool Valid=> Max is 3 or 4 && Rank>0 && Rank<=Max && Progress>=0 && Required>=0 && (Rank==Max || (Required>0 && Progress<=Required));
    internal string Label=>Rank==Max?$"Game · Rank {Rank} · Complete":$"Game · Rank {Rank} · {Progress} / {Required}";
}
internal enum Entry { Aetheryte, Current, Quest, Unlock, Adventure, Fish, BigFish, Spell, Achievement, Minion, Mount, Music, Triad, Gather, Hunt, Vendor, Fate, Rank, Gear, Drop, Reward, FishingHole }
internal enum State { Unverified, Missing, Complete, Reference, Reviewed, Unavailable }

internal sealed record Area(uint Id, ushort Size, short OffsetX, short OffsetZ, string Texture, string Name)
{
    internal Spot? FromWorld(float x, float z)
    {
        if (Size==0) return null;
        return FromPixel((x+OffsetX)*Size/100f+1024,(z+OffsetZ)*Size/100f+1024);
    }
    internal Spot? FromCoords(float x,float y) => FromPixel((x-1)*Size*2048f/4100,(y-1)*Size*2048f/4100);
    internal Spot? FromPixel(float u,float v)
    {
        if (Size==0 || !(u is >= 0 and <= 2048 && v is >= 0 and <= 2048)) return null;
        return new(Id,new(u/2048,v/2048),new((u-1024)*100f/Size-OffsetX,(v-1024)*100f/Size-OffsetZ),
                   new(1 + u*4100/(Size*2048f),1 + v*4100/(Size*2048f)));
    }
}
internal sealed record Spot(uint Map,Vector2 UV, Vector2 World, Vector2 Display,float? Elevation=null)
{
    public string Coords => $"{Display.X:0.0}, {Display.Y:0.0}";
    internal float Dist(Spot? other) => other is not null && other.Map==Map?Vector2.Distance(World,other.World):float.MaxValue;
}
internal sealed record Zone(uint Id,string Name,string Region,string Expansion,uint Map,uint Version)
{
    public List<Objective> Entries { get; } = [];
    public List<uint> Maps { get; } = [];
    public Totals Tally = new();
    public int MaxRank;
    public int References;
    public SharedFate? Shared;
}
internal sealed record Objective(uint Zone,Entry Type,uint Id,string Name,string Details,Spot? At=null,uint Item=0)
{
    public uint Job {get;init;} = Type switch {Entry.Fish or Entry.BigFish or Entry.FishingHole=>18u,Entry.Spell=>36u,_=>0};
    public string Key { get; } = $"{Zone}/{(int)Type}/{Id}";
    public Layer Layer => Type switch {
        Entry.Current or Entry.Aetheryte=>Layer.Flight, Entry.Quest or Entry.Unlock=>Layer.Quests,
        Entry.Adventure=>Layer.Sights,Entry.Gather=>Layer.Gathering,Entry.Fish or Entry.BigFish or Entry.FishingHole=>Layer.Fishing,
        Entry.Hunt=>Layer.Hunts,Entry.Vendor or Entry.Reward=>Layer.Merchants,Entry.Achievement=>Layer.Achievements,
        Entry.Fate or Entry.Rank=>Layer.Events,Entry.Drop=>Layer.Monsters,_=>Layer.Collectibles };
    public string Caption => Type switch {
        Entry.Adventure=>"Sightseeing",Entry.BigFish=>"Big Fish",Entry.Current=>"Aether current",
        Entry.Spell=>"Blue magic",Entry.Music=>"Orchestrion",Entry.Triad=>"Triple Triad", Entry.Gather=>"Gathering",
        Entry.Rank=>"Shared FATE",Entry.Fate=>"FATE",Entry.Reward=>"Exchange",Entry.Gear=>"Glamour",
        Entry.Drop=>"Monster material",Entry.FishingHole=>"Fishing hole",Entry.Unlock=>"Unlock quest",_=>Type.ToString()};
    public string? Duo => Type switch { Entry.Fish=>"Fishing",Entry.BigFish=>"BigFish",Entry.Adventure=>"Sightseeing",Entry.Spell=>"Spells",
        Entry.Minion=>"Minions", Entry.Mount=>"Mounts",Entry.Achievement=>"Achievements", _=>null };
    public bool Measured => Type <= Entry.Gather;
    public State Reading = Type <= Entry.Gather ? State.Unverified : State.Reference;
    public bool IsShared(Dictionary<string,HashSet<uint>>? shared) =>
        Reading==State.Missing && shared != null && Duo is { } cat && shared.TryGetValue(cat,out var ids) &&
        ids!=null && ids.Contains(Type is Entry.Fish or Entry.BigFish ? Item : Id);
}
internal sealed class Totals
{
    public int Done, Missing, Pending;
    public int Known => Done + Missing;
    public string Label => Known>0 ? $"{Done}/{Known}  ·  {100f*Done/Known:0.#}%" : "Unverified";
    public void Count(State value, int delta)
    {
        if (value==State.Complete) Done+=delta;
        else if (value==State.Missing) Missing+=delta;
        else if (value is State.Unverified or State.Unavailable) Pending+=delta;
    }
}
internal sealed class World
{
    public readonly Dictionary<uint,Zone> Zones=[];
    public readonly Dictionary<uint,Area> Maps=[];
    public readonly Dictionary<string,Objective> ByKey=[];
    public readonly List<Objective> Measured=[];
    public readonly Totals All=new();
    public readonly Dictionary<uint,Totals> Expansion=[];
    public readonly List<string> Unavailable=[];
    public bool Add(Objective o)
    {
        if (o.Id==0 || string.IsNullOrWhiteSpace(o.Name) || !Zones.TryGetValue(o.Zone,out var z) || !ByKey.TryAdd(o.Key,o)) return false;
        z.Entries.Add(o);
        if(!o.Measured) z.References++;
        if (!Expansion.ContainsKey(z.Version)) Expansion[z.Version]=new();
        if (o.Measured) { Measured.Add(o); Account(o,z,o.Reading,1); }
        return true;
    }
    // Live spawns and optional source listings belong to a single character session.
    private readonly HashSet<string> sessionKeys=[];
    internal bool AddReference(Objective o)
    {
        if(o.Measured || !Add(o)) return false;
        sessionKeys.Add(o.Key);
        return true;
    }
    private void Account(Objective o,Zone z,State s,int delta)
    {
        z.Tally.Count(s,delta);
        Expansion[z.Version].Count(s,delta);
        All.Count(s,delta);
    }
    internal void Clear()
    {
        foreach(var z in Zones.Values)
        {
            z.Shared=null;
            if(sessionKeys.Count!=0) z.References-=z.Entries.RemoveAll(o=>sessionKeys.Contains(o.Key));
        }
        foreach(var key in sessionKeys) ByKey.Remove(key);
        sessionKeys.Clear();
        foreach(var row in Measured) if(row.Reading!=State.Unverified) Observe(row,State.Unverified,null,default);
    }
    internal bool Observe(Objective o,State s, Journal? book,DateTimeOffset now)
    {
        if (!o.Measured || s==o.Reading || s is State.Reference or State.Reviewed) return false;
        var old=o.Reading;
        var z=Zones[o.Zone];
        Account(o,z,old,-1); o.Reading=s; Account(o,z,s,1);
        if(old!=State.Missing || s!=State.Complete || book==null) return false;
        if(book.Discoveries.Exists(item=>item.Key==o.Key)) return false;
        book.Discoveries.Insert(0,new(o.Key,now));
        if (book.Discoveries.Count>128) book.Discoveries.RemoveRange(128,book.Discoveries.Count-128);
        return true;
    }
    public State Status(Objective o,Journal j) => !o.Measured && j.Reviewed.Contains(o.Key)?State.Reviewed:o.Reading;
    public bool Visible(Objective o,Journal j)
    {
        if ((j.HiddenLayers & (1<<(int)o.Layer))!=0 || (j.OnlyPins && !j.Pins.Contains(o.Key))) return false;
        return Status(o,j) is State.Complete or State.Reviewed ? !j.HideDone : !j.HidePending;
    }
    public Objective? NearestAetheryte(Objective o) => o.At==null?null:Zones[o.Zone].Entries
        .Where(a=>a.Type==Entry.Aetheryte && a.At?.Map==o.At.Map && a.Reading==State.Complete && a.Key!=o.Key)
        .MinBy(a=>o.At.Dist(a.At));
}
