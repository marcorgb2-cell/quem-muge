using System;
using System.Collections.Generic;
using System.Linq;
using QuemMuge.Shared;
using QuemMuge.Shared.Net;

namespace QuemMuge.Server;

/// <summary>Todas as salas de um servidor, indexadas pelo código de acesso.</summary>
public sealed class RoomManager
{
    /// <summary>Caracteres dos códigos gerados (sem 0/O, 1/I, que se confundem).</summary>
    public const string CodeAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
    public const int GeneratedCodeLength = 6;

    private readonly Dictionary<string, Room> _rooms = new();
    private readonly Random _rng;

    /// <summary>Salas novas exigem gravação dos Animais (desligado só nos testes das regras de salas).</summary>
    public bool RequireRecordings { get; set; } = true;

    public RoomManager(int seed = 0) => _rng = seed == 0 ? new Random() : new Random(seed);

    public IEnumerable<Room> Rooms => _rooms.Values;

    public Room Find(string code) =>
        code != null && _rooms.TryGetValue(code.Trim().ToUpperInvariant(), out var r) ? r : null;

    public Room RoomOf(int memberId) => _rooms.Values.FirstOrDefault(r => r.Get(memberId) != null);

    public static bool IsValidCode(string code) =>
        code != null && code.Length is >= 4 and <= 8 && code.All(c => (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9'));

    /// <summary>Cria uma sala com o criador como anfitrião. "Partida rápida" ignora as configurações enviadas.</summary>
    public (Room room, string error) Create(int hostId, string hostName, string settingsJson, bool custom)
    {
        if (RoomOf(hostId) != null) return (null, "Já estás numa sala.");
        var requested = MatchSettings.FromJson(settingsJson);
        MatchSettings settings;
        if (custom) settings = requested;
        else
        {
            settings = MatchSettings.Defaults();
            settings.RoomName = requested.RoomName;
            settings.IsPublic = requested.IsPublic;
            settings.AccessCode = requested.AccessCode;
        }
        string code = settings.AccessCode;
        if (!string.IsNullOrEmpty(code))
        {
            if (!IsValidCode(code)) return (null, "Código inválido: usa 4 a 8 letras/números.");
            if (_rooms.ContainsKey(code)) return (null, "Esse código já está a ser usado noutra sala.");
        }
        else code = NewCode();
        var room = new Room(this, code, settings, custom) { RequireRecordings = RequireRecordings };
        _rooms[code] = room;
        room.Join(hostId, hostName);
        return (room, null);
    }

    private string NewCode()
    {
        while (true)
        {
            var chars = new char[GeneratedCodeLength];
            for (int i = 0; i < chars.Length; i++) chars[i] = CodeAlphabet[_rng.Next(CodeAlphabet.Length)];
            string c = new(chars);
            if (!_rooms.ContainsKey(c)) return c;
        }
    }

    internal bool Rename(Room room, string newCode)
    {
        if (_rooms.ContainsKey(newCode)) return false;
        _rooms.Remove(room.Code);
        _rooms[newCode] = room;
        return true;
    }

    public void Close(Room room) => _rooms.Remove(room.Code);

    public List<RoomSummary> PublicSummaries() =>
        _rooms.Values.Where(r => r.IsPublic).Select(r => r.ToSummary()).OrderBy(s => s.Name).ToList();
}
