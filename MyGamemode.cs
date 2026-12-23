using NFMWorldLibrary;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Backend.Gamemodes;
using NFMWorldLibrary.Gamemodes;
using NFMWorldLibrary.Gamemodes.DotNet;
using NFMWorldLibrary.Helpers;
using NFMWorldLibrary.Multiplayer;
using TightPack;

[assembly: Gamemode(Name = "My Gamemode", Description = "A lap race.")]

[assembly: GamemodeConfigProperty(Name = "laps", Type = typeof(string), Label = "Laps", Description = "Laps to finish.")]
[assembly: GamemodeConfigPropertyOption("laps", Label = "Stage default", Value = "stage")]
[assembly: GamemodeConfigPropertyOption("laps", Label = "1", Value = "1")]
[assembly: GamemodeConfigPropertyOption("laps", Label = "3", Value = "3")]

namespace MyPlugin;

internal static class Rules
{
    public static ushort Laps(BackendStage stage, Dictionary<string, object>? config)
        => ushort.TryParse(config?.GetValueOrDefault("laps")?.ToString(), out var laps) && laps > 0
            ? laps
            : stage.StageLoader.nlaps;
}

/// <summary>The client half: cars, physics and HUD. It reports progress; the server decides.</summary>
public sealed class MyGamemode : PluginGamemode
{
    private readonly PhysicsController _physics;
    private bool _racing;
    private bool _finished;
    private int _countdown;
    private int _inner;

    public MyGamemode(
        ClientGamemodeParameters parameters,
        IGamemodeContext context,
        string gamemodeId,
        Dictionary<string, object>? config = null
    ) : base(parameters, context, gamemodeId, config)
    {
        _physics = new PhysicsController(Players, CurrentStage);
        RegisterPhysicsController(_physics);
    }

    public override bool UsesStandardRaceCompletion => true;

    public override void Begin()
    {
        base.Begin();
        CurrentStage.Nlaps = Rules.Laps(CurrentStage, Config);
        _physics.CarCollisionsEnabled = true;

        for (var i = 0; i < Players.Count; i++)
        {
            var player = Players[i];
            var start = CurrentStage.GetStartTransform(i, Players.Count);
            var car = new BackendCar(player.Info, i, start.Position.X, start.Position.Z);
            car.PlaceAt(start);
            player.Car = car;

            // Only the client that owns a bot drives it.
            if (player.Info.IsBot
                && (player.Info.OwnerId == Guid.Empty || player.Info.OwnerId == ClientPlayer?.Info.Id))
                AttachBot("classic", player);
        }

        _racing = false;
        _finished = false;
        _countdown = 3;
        _inner = GamemodeUtils.CountdownInterval;
        HudState.Finished = false;
        HudState.ClientWon = false;
        HudState.ClientLost = false;
        HudState.ResultTitle = null;
        HudState.StateText = null;
        HudState.TotalLaps = CurrentStage.Nlaps;
        HudState.Lap = 1;
    }

    public override void End()
    {
        CurrentStage.Nlaps = CurrentStage.StageLoader.nlaps;
        base.End();
    }

    public override void Reset()
    {
        base.Reset();
        Begin();
    }

    public override void Forfeit() => SendServerEvent<ClientEvent>(new ForfeitEvent());

    private bool Owns(ClientSidePlayer player)
        => player == ClientPlayer
           || player.Info.IsBot && (player.Info.OwnerId == ClientPlayer?.Info.Id || !IsMultiplayer);

    public override void GameTick()
    {
        base.GameTick();

        if (_finished)
        {
            _physics.GameTick();

            return;
        }

        if (!_racing)
        {
            HudState.CountdownTimer = _countdown;

            if (--_inner <= 0)
            {
                _inner = GamemodeUtils.CountdownInterval;
                _countdown--;
            }

            return;
        }

        _physics.GameTick();

        foreach (var player in Players)
        {
            if (player.Car is not { } car)
                continue;

            FixHoopHelper.HandleFixHoops(CurrentStage, car);

            if (Owns(player) && !car.Wasted && CheckPointHelper.HandleCheckPoint(CurrentStage, car))
                SendServerEvent<ClientEvent>(new CheckpointEvent(player.Index, car.CurrentCheckpoint, car.CurrentLap));
        }

        CheckPointHelper.CalculatePositions(CurrentStage, Players);
        HudState.TotalRacers = Players.Count;

        if (ClientPlayer?.Car is { } own)
        {
            UpdateHudAndSounds(own);
            HudState.Lap = Math.Min(own.CurrentLap + 1, CurrentStage.Nlaps);
            HudState.Position = own.Placement + 1;
        }
    }

    public override void OnServerEvent(ReadOnlySpan<byte> payload)
    {
        base.OnServerEvent(payload);
        Apply(TightPackSerializer.Deserialize<ServerEvent>(payload));
    }

    public override void OnServerState(ReadOnlySpan<byte> payload)
    {
        base.OnServerState(payload);
        Apply(TightPackSerializer.Deserialize<ServerEvent>(payload));
    }

    private void Apply(ServerEvent? message)
    {
        switch (message)
        {
            case GoEvent:
                _racing = true;
                HudState.CountdownTimer = 0;

                break;
            case FinishedEvent finish when !_finished:
                _finished = true;

                foreach (var player in Players)
                    if (player.Car is { } car)
                        car.CarPhysics.Halted = true;

                StandardRace.FinishHud(
                    HudState,
                    ClientPlayer,
                    finish.WinnerSlot >= 0 ? Players[finish.WinnerSlot] : null
                );

                break;
        }
    }
}

/// <summary>The server half: runs the countdown, checks every claim and picks the winner.</summary>
public sealed class MyServerGamemode(
    ServerGamemodeParameters parameters,
    IServerGamemodeContext context,
    string gamemodeId,
    Dictionary<string, object>? config = null
)
    : PluginServerGamemode(parameters, context, gamemodeId, config)
{
    private RaceProgress[] _progress = [];
    private int _countdown;
    private int _inner;
    private bool _started;
    private bool _racing;
    private int _winnerSlot = -1;
    private bool _finished;
    private ushort _laps;

    public override void Begin()
    {
        base.Begin();
        _progress = Players.Select(player => new RaceProgress { PlayerId = player.Id }).ToArray();
        _laps = Rules.Laps(CurrentStage, Config);
        CurrentStage.Nlaps = _laps;
        _started = _racing = _finished = false;
        _winnerSlot = -1;
    }

    public override void StartRace()
    {
        base.StartRace();
        _started = true;
        _countdown = 3;
        _inner = GamemodeUtils.ServerCountdownInterval;
    }

    public override void GameTick()
    {
        base.GameTick();

        if (!_started || _racing || --_inner > 0)
            return;

        _inner = GamemodeUtils.ServerCountdownInterval;

        if (--_countdown <= 0)
        {
            _racing = true;
            BroadcastEvent<ServerEvent>(new GoEvent());
        }
    }

    /// <summary>Catches up a client that joins late, such as a spectator.</summary>
    public override ReadOnlyMemory<byte>? CaptureState()
    {
        if (_finished)
            return TightPackSerializer.Serialize<ServerEvent>(new FinishedEvent(_winnerSlot));

        return _racing ? TightPackSerializer.Serialize<ServerEvent>(new GoEvent()) : null;
    }

    public override void OnClientEvent(Guid clientId, ReadOnlySpan<byte> payload)
    {
        base.OnClientEvent(clientId, payload);

        switch (TightPackSerializer.Deserialize<ClientEvent>(payload))
        {
            case ForfeitEvent:
                Forfeit(clientId);

                break;
            case CheckpointEvent claim when _racing && !_finished:
                Record(clientId, claim);

                break;
        }
    }

    public override void OnClientDisconnected(Guid clientId) => Forfeit(clientId);

    private void Record(Guid sender, CheckpointEvent claim)
    {
        if ((uint)claim.Slot >= (uint)Players.Count)
            return;

        var racer = Players[claim.Slot];

        // A client may only speak for itself and the bots it simulates.
        if (racer.Id != sender && !(racer.IsBot && (racer.OwnerId == sender || racer.OwnerId == Guid.Empty)))
            return;

        var progress = _progress[claim.Slot];

        if (progress.Forfeited
            || !StandardRace.IsPlausibleCheckpoint(
                claim.Checkpoint,
                claim.Lap,
                progress.Checkpoint,
                progress.Lap,
                CurrentStage.Checkpoints.Count,
                _laps,
                GetPlayerPosition(racer.Id),
                CurrentStage.Checkpoints
            ))
            return;

        progress.Checkpoint = claim.Checkpoint;
        progress.Lap = claim.Lap;

        if (progress.Lap >= _laps)
            Finish(claim.Slot);
    }

    private void Forfeit(Guid playerId)
    {
        foreach (var progress in _progress)
            if (progress.PlayerId == playerId)
                progress.Forfeited = true;

        if (!_finished && _progress.All(progress => progress.Forfeited))
            Finish(-1);
    }

    private void Finish(int winnerSlot)
    {
        _finished = true;
        _winnerSlot = winnerSlot;
        BroadcastEvent<ServerEvent>(new FinishedEvent(winnerSlot));
        FinishRace(
            TimeSpan.Zero,
            StandardRace.BuildStandings(Players, _progress, winnerSlot >= 0 ? Players[winnerSlot].Id : null)
        );
    }
}

[TightPackable]
[TightPackUnion(0, typeof(CheckpointEvent))]
[TightPackUnion(1, typeof(ForfeitEvent))]
public abstract partial record ClientEvent;

[TightPackable]
public partial record CheckpointEvent(int Slot, ushort Checkpoint, byte Lap) : ClientEvent;

[TightPackable]
public partial record ForfeitEvent : ClientEvent;

[TightPackable]
[TightPackUnion(0, typeof(GoEvent))]
[TightPackUnion(1, typeof(FinishedEvent))]
public abstract partial record ServerEvent;

[TightPackable]
public partial record GoEvent : ServerEvent;

[TightPackable]
public partial record FinishedEvent(int WinnerSlot) : ServerEvent;
