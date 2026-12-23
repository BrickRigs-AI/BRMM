using DiscordRPC;
using DiscordRPC.Logging;
using System;

namespace BRMM_EXPER.Functions;

internal sealed class DiscordRpcService : IDisposable
{
    private const string ClientId = "1370904178523635802";

    private DiscordRpcClient? _client;
    private Timestamps? _sessionStart;
    private string _lastDetails = "Browsing BRMM";
    private string _lastState = "Idle";

    public bool IsEnabled => _client is { IsDisposed: false };

    public void SetEnabled(bool enabled)
    {
        if (enabled)
            InitializeRPC();
        else
            Shutdown();
    }

    public void InitializeRPC()
    {
        if (_client is { IsDisposed: false })
            return;

        try
        {
            _sessionStart ??= Timestamps.Now;

            _client = new DiscordRpcClient(ClientId)
            {
                Logger = new ConsoleLogger { Level = DiscordRPC.Logging.LogLevel.Warning }
            };

            _client.Initialize();
            SetPresence(_lastDetails, _lastState);
        }
        catch (Exception ex)
        {
            DevLog.Warn($"Discord RPC failed to initialize: {ex.Message}");
            Shutdown();
        }
    }

    public void SetPresence(string details, string state)
    {
        _lastDetails = details;
        _lastState = state;

        if (_client is not { IsDisposed: false })
            return;

        try
        {
            _client.SetPresence(new RichPresence
            {
                Details = details,
                State = state,
                Timestamps = _sessionStart
            });
        }
        catch (Exception ex)
        {
            DevLog.Warn($"Discord RPC update failed: {ex.Message}");
        }
    }

    public void Shutdown()
    {
        if (_client is null)
            return;

        try
        {
            if (!_client.IsDisposed)
            {
                _client.ClearPresence();
                _client.Dispose();
            }
        }
        catch
        {
            // Ignore shutdown errors
        }
        finally
        {
            _client = null;
        }
    }

    public void Dispose() => Shutdown();
}