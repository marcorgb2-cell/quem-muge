using System.Threading;
using Godot;
using Godot.Collections;

namespace QuemMuge.Client.Audio;

/// <summary>
/// Apanha erros do motor sobre o microfone. O Godot só aceita microfones de 1 ou 2 canais; com um
/// microfone de mais canais (ex.: "Microphone Array" de portátil com 4) o motor repete o erro
/// "unsupported channel count in microphone" milhares de vezes por segundo e o jogo deixa de
/// responder. Aqui só se conta (pode ser chamado de outra thread); <see cref="VoiceChat"/> desliga
/// esse microfone no frame seguinte.
/// </summary>
public partial class MicGuard : Logger
{
    public const string ChannelError = "unsupported channel count in microphone";
    private static MicGuard _instance;
    private static int _channelErrors;

    public static void Install()
    {
        if (_instance != null) return;
        _instance = new MicGuard();
        OS.AddLogger(_instance);
    }

    /// <summary>Erros de canais desde a última chamada (e põe a contagem a zero).</summary>
    public static int TakeChannelErrors() => Interlocked.Exchange(ref _channelErrors, 0);

    public override void _LogError(string function, string file, int line, string code, string rationale,
        bool editorNotify, int errorType, Array<ScriptBacktrace> scriptBacktraces)
    {
        if ((code != null && code.Contains(ChannelError)) || (rationale != null && rationale.Contains(ChannelError)))
            Interlocked.Increment(ref _channelErrors);
    }
}

/// <summary>Microfone que o jogo não consegue usar: não lê nada; o motivo fica em <see cref="VoiceChat.MicError"/>.</summary>
public sealed class BlockedMicSource : IMicSource
{
    private readonly string _error;
    public BlockedMicSource(string device, string error) { Description = device; _error = error; }
    public bool IsReal => true;
    public string Description { get; }
    public string Start(Node owner) => _error;
    public void Stop() { }
    public void Read(System.Collections.Generic.List<float> output) { }
}
