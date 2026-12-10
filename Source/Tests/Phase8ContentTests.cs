using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using QuemMuge.Client;
using QuemMuge.Client.Actors;
using QuemMuge.Client.Audio;
using QuemMuge.Client.Net;
using QuemMuge.Client.World;
using QuemMuge.Server;
using QuemMuge.Shared;
using QuemMuge.Shared.Audio;
using QuemMuge.Shared.Net;

namespace QuemMuge.Tests;

/// <summary>
/// v0.8.0: textura do chão, som ambiente, novo Caçador, macaco e cocos dos Animais.
/// </summary>
public static class Phase8ContentTests
{
    private const int BasePort = 47890;
    private static Node Root => TestRunner.Current;

    private static async Task Frames(int n)
    {
        for (int i = 0; i < n; i++) await Root.ToSignal(Root.GetTree(), SceneTree.SignalName.PhysicsFrame);
    }

    private static async Task Until(Func<bool> cond, string what, int maxFrames = 600)
    {
        for (int i = 0; i < maxFrames; i++)
        {
            if (cond()) return;
            await Frames(1);
        }
        throw new AssertionException($"tempo esgotado à espera de: {what}");
    }

    // ---------- Chão ----------

    [Test]
    public static void Ground_TexturedWithMipmaps()
    {
        var mat = MapBuilder.GroundMaterial();
        Assert.True(mat.GetShaderParameter("albedo_tex").As<Texture2D>() != null, "textura de cor");
        Assert.True(mat.GetShaderParameter("normal_tex").As<Texture2D>() != null, "textura de relevo");
        var mean = mat.GetShaderParameter("tex_mean").AsVector3();
        Assert.True(mean.Y > mean.X && mean.Y > mean.Z, $"a relva é verde em média ({mean})");
        foreach (var f in System.IO.Directory.GetFiles(ProjectSettings.GlobalizePath("res://Assets"), "*.import", System.IO.SearchOption.AllDirectories)
                     .Where(f => f.EndsWith(".png.import") || f.EndsWith(".jpg.import")))
            Assert.True(System.IO.File.ReadAllText(f).Contains("mipmaps/generate=true"), System.IO.Path.GetFileName(f) + " sem mipmaps");
        // O terreno usa o material com textura e tem coordenadas de textura.
        var map = MapBuilder.Build(new WorldMap(5), withEnvironment: false);
        var terrain = map.GetNode<MeshInstance3D>("Terreno");
        Assert.True(terrain.Mesh.SurfaceGetMaterial(0) == mat, "terreno com a textura");
        Assert.True(terrain.Mesh.SurfaceGetArrays(0)[(int)Mesh.ArrayType.TexUV].Obj is Vector2[] uv && uv.Length > 0, "UVs do terreno");
        map.Free();
    }

    // ---------- Som ambiente ----------

    [Test]
    public static async Task Ambient_LoopsOnItsOwnVolume()
    {
        var stream = GD.Load<AudioStream>(AmbientSound.Path);
        Assert.True(stream is AudioStreamOggVorbis, "ficheiro .ogg");
        Assert.True(stream.GetLength() > 20, $"som com duração ({stream.GetLength():0.0} s)");
        var a = new AmbientSound();
        Root.AddChild(a);
        await Frames(2);
        Assert.True(a.Playing, "a tocar");
        Assert.True(((AudioStreamOggVorbis)a.Stream).Loop, "em ciclo");
        Assert.Equal(AudioBuses.Ambient, a.Bus.ToString());
        a.QueueFree();

        var p = new AudioPrefs { AmbientVolume = 0.25f };
        AudioBuses.ApplyVolumes(p);
        Assert.Near(Mathf.LinearToDb(0.25f), AudioServer.GetBusVolumeDb(AudioServer.GetBusIndex(AudioBuses.Ambient)), 0.01f);
        var bad = new AudioPrefs { AmbientVolume = float.NaN };
        bad.Sanitize();
        Assert.Near(0.6f, bad.AmbientVolume, 0.001f, "valor inválido corrigido");
        AudioBuses.ApplyVolumes(new AudioPrefs());
    }

    // ---------- Caçador ----------

    [Test]
    public static async Task Hunter_ModelAnimatesAndHoldsRifle()
    {
        var h = HunterVisual.Create();
        Root.AddChild(h);
        await Frames(2);
        Assert.True(h.Rifle != null && h.Rifle.IsInsideTree(), "espingarda presa à mão");
        Assert.Equal(HunterVisual.IdleAnim, h.CurrentAnimation, "parado");
        h.UpdateLocomotion(1.6f, 5f);
        Assert.Equal(HunterVisual.WalkAnim, h.CurrentAnimation, "a andar");
        h.UpdateLocomotion(5f, 5f);
        Assert.Equal(HunterVisual.RunAnim, h.CurrentAnimation, "a correr");
        h.Shoot();
        Assert.Equal(HunterVisual.ShootAnim, h.CurrentAnimation, "a disparar");
        h.UpdateLocomotion(0f, 5f);
        Assert.Equal(HunterVisual.ShootAnim, h.CurrentAnimation, "o tiro acaba antes de voltar a andar");
        // A arma segue a mão: fica à frente do corpo e à altura do peito/cintura.
        var local = h.ToLocal(h.Rifle.GlobalPosition);
        Assert.True(local.Y > 0.6f && local.Y < 1.6f, $"altura da arma {local.Y:0.00}");
        h.QueueFree();
    }

    // ---------- Macaco ----------

    [Test]
    public static void Monkey_IsAPlayableSpecies()
    {
        var s = SpeciesCatalog.Get("macaco");
        Assert.True(s != null, "macaco no catálogo");
        Assert.Equal("Macaco", s.Name);
        Assert.Equal("res://Assets/Animals/Monkey/monkey.FBX", SpeciesCatalog.ModelPath(s));
        var v = AnimalVisual.Create(s);
        var sk = v.FindChildren("*", "Skeleton3D", true, false).OfType<Skeleton3D>().First();
        foreach (var bone in MonkeyAnimations.UsedBones()) Assert.True(sk.FindBone(bone) >= 0, $"osso {bone}");
        // As animações mexem mesmo os ossos (andar: pernas em sentidos opostos).
        var player = v.FindChildren("*", "AnimationPlayer", true, false).OfType<AnimationPlayer>().First();
        var walk = player.GetAnimation("Walk");
        int track = walk.FindTrack(new NodePath(player.GetNode(player.RootNode).GetPathTo(sk) + ":b_Left_Leg01"), Animation.TrackType.Rotation3D);
        Assert.True(track >= 0, "pista da perna");
        var a = walk.RotationTrackInterpolate(track, 0.25);
        var b = walk.RotationTrackInterpolate(track, 0.75);
        Assert.True(a.AngleTo(b) > Mathf.DegToRad(30), "a perna balança");
        Assert.Equal(Animation.LoopModeEnum.None, player.GetAnimation("Death").LoopMode, "cair não repete");
        v.Free();
        // O servidor aceita a escolha e cria NPCs macacos.
        var mgr = new RoomManager(seed: 3) { RequireRecordings = false };
        var (room, _) = mgr.Create(1, "Ana", MatchSettings.Defaults().ToJson(), true);
        room.Join(2, "Bruno");
        Assert.Equal(null, room.PickSpecies(2, "macaco"));
        Assert.Equal(null, room.SetTeam(1, 1, Team.Hunter));
        Assert.Equal(null, room.SetTeam(1, 2, Team.Animal));
        Assert.Equal(null, room.StartMatch(1, 9));
        room.Update(0);
        Assert.True(room.Match.Npcs.Count(n => n.SpeciesId == "macaco") >= 1, "manada de macacos");
    }

    // ---------- Cocos ----------

    private static Room Playing()
    {
        var mgr = new RoomManager(seed: 3) { RequireRecordings = false };
        var (room, _) = mgr.Create(1, "Ana", MatchSettings.Defaults().ToJson(), true);
        room.Join(2, "Bruno");
        room.Join(3, "Carla");
        room.SetTeam(1, 1, Team.Hunter);
        room.SetTeam(1, 2, Team.Animal);
        room.SetTeam(1, 3, Team.Animal);
        room.PickSpecies(2, "vaca");
        room.PickSpecies(3, "macaco");
        Assert.Equal(null, room.StartMatch(1, 4));
        room.Update(0);
        return room;
    }

    [Test]
    public static void Poop_OnlyLiveAnimalsWithCooldown()
    {
        var room = Playing();
        var m = room.Match;
        m.Outbox.Clear();
        Assert.Equal(null, room.Poop(1), "o Caçador não faz cocos");
        var pos = room.Poop(2);
        Assert.True(pos != null, "Animal faz um coco");
        var cow = room.Simulation.Players[2];
        Assert.Near(room.Simulation.Map.HeightAt(cow.State.Position), pos.Value.Y, 0.5f, "no chão");
        var fwd = Movement.Forward(cow.State.Yaw);
        Assert.True((new Vector2(pos.Value.X, pos.Value.Z) - cow.State.Position).Dot(fwd) < 0, "atrás do animal");
        Assert.True(m.Outbox.Any(o => o.To == 0 && o.Packet.ToArray()[0] == (byte)Msg.PoopDropped), "todos veem o coco");
        Assert.Equal(null, room.Poop(2), "ainda a esperar");
        Assert.True(room.Poop(3) != null, "outro Animal pode");
        room.Update(MatchRules.PoopCooldown + 0.1);
        Assert.True(room.Poop(2) != null, "depois da espera, outra vez");
        Assert.Equal(3, m.PoopsDropped);
        // Apanhado: já não faz cocos.
        room.Simulation.RemovePlayer(3);
        room.Update(MatchRules.PoopCooldown * 2 + 0.2);
        Assert.Equal(null, room.Poop(3), "apanhado não faz cocos");
    }

    [Test]
    public static async Task Net_PoopReachesEveryone()
    {
        var server = new GameServer { ServerName = "Teste" };
        Root.AddChild(server);
        Assert.Equal(null, server.Start(BasePort, discovery: false));
        var clients = new GameClient[3];
        var got = new List<PoopInfo>[3];
        try
        {
            for (int i = 0; i < 3; i++)
            {
                var c = new GameClient();
                Root.AddChild(c);
                int k = i;
                got[k] = new List<PoopInfo>();
                c.PoopDropped += p => got[k].Add(p);
                c.Connect("127.0.0.1", server.Port, $"P{i + 1}");
                clients[i] = c;
            }
            await Until(() => clients.All(c => c.Status == ClientStatus.Online), "todos ligados", 1200);
            clients[0].CreateRoom(new MatchSettings { RoomName = "Cocos" }, custom: true);
            await Until(() => clients[0].Room != null, "sala criada", 900);
            foreach (var c in clients.Skip(1)) c.JoinRoom(clients[0].Room.Code);
            await Until(() => clients.All(c => c.Room != null && c.Room.Members.Count == 3), "todos na sala", 1200);
            var rec = SyntheticSound.EncodeFrames(SyntheticSound.Moo(1f));
            foreach (var c in clients) c.UploadRecording(rec);
            await Until(() => clients.All(c => c.Room.Members.All(m => m.HasRecording)), "gravações feitas", 1200);
            clients[0].StartMatch();
            await Until(() => clients.All(c => c.Room.Phase == RoomPhase.Playing && c.MatchState?.Round == 1), "ronda 1", 900);

            var hunter = clients.First(c => c.Me.PlayingAs == Team.Hunter);
            var animal = clients.First(c => c.Me.PlayingAs == Team.Animal);
            hunter.Poop(); // ignorado pelo servidor
            animal.Poop();
            await Until(() => got.All(g => g.Count >= 1), "todos recebem o coco", 600);
            await Frames(20);
            Assert.True(got.All(g => g.Count == 1), "só o coco do Animal (o do Caçador foi recusado)");
            Assert.True(got.All(g => g[0].OwnerId == animal.PlayerId), "de quem é");
            Assert.True(got.Select(g => g[0].Position).Distinct().Count() == 1, "mesma posição para todos");
            animal.Poop(); // ainda dentro da espera: recusado
            await Frames(30);
            Assert.True(got.All(g => g.Count == 1), "espera entre cocos");
        }
        finally
        {
            foreach (var c in clients.Where(c => c != null)) { c.Disconnect(); c.QueueFree(); }
            server.Stop();
            server.QueueFree();
        }
    }

    [Test]
    public static void Protocol_VersionBumpedForNewMessages()
    {
        Assert.True(NetConfig.ProtocolVersion >= 5, "os jogos 0.7 não podem juntar-se a 0.8 (mensagens novas)");
        var w = new PacketWriter(Msg.PoopDropped).Int(7).Int(2).Vec3(new Vector3(1, 2, 3)).Float(0.1f);
        var r = new PacketReader(w.ToArray());
        Assert.Equal(Msg.PoopDropped, r.Type);
        Assert.Equal(7, r.Int());
    }
}
