using System.Diagnostics;
using SerialX.App.Models;
using SerialX.Core;
using SerialX.Core.Transport;

namespace SerialX.App;

/// <summary>一个已创建的会话及其配置，供标签栏与发送区引用。</summary>
public sealed class SessionHandle
{
    public SessionHandle(ushort id, string name, ConnectionKind kind, SessionConfigModel config, ITransport transport, Session session)
    {
        Id = id;
        Name = name;
        Kind = kind;
        Config = config;
        Transport = transport;
        Session = session;
    }

    public ushort Id { get; }

    public string Name { get; private set; }

    public ConnectionKind Kind { get; }

    public SessionConfigModel Config { get; private set; }

    public ITransport Transport { get; private set; }

    public Session Session { get; private set; }

    internal void ReplaceRuntime(SessionConfigModel config, ITransport transport, Session session)
    {
        Config = config;
        Transport = transport;
        Session = session;
        Name = config.Name;
        Interlocked.Exchange(ref _txCount, 0);
    }

    public TransportState State => Transport.Status.State;

    public bool IsFaulted => Session.IsFaulted;

    private long _txCount;

    public long TxCount => Interlocked.Read(ref _txCount);

    internal void RecordWrite(int count) => Interlocked.Add(ref _txCount, count);
}

/// <summary>
/// 会话生命周期协调器：按配置创建 Session/Transport、注册到统一时间轴，
/// 关闭时按逆序释放订阅、Session、Transport 与时间轴引用。
/// </summary>
public sealed class SessionManager : IAsyncDisposable
{
    private readonly object _gate = new();
    private readonly Dictionary<ushort, SessionHandle> _sessions = new();
    private readonly Dictionary<ushort, EventHandler<SessionStatsSnapshot>> _statsHandlers = new();
    private readonly Dictionary<ushort, EventHandler<Exception>> _faultHandlers = new();
    private readonly Action<Session> _register;
    private readonly Action<Session> _unregister;
    private readonly SemaphoreSlim _createGate = new(1, 1);
    private ushort _nextId = 1;
    private bool _disposed;

    public SessionManager(Action<Session> register, Action<Session> unregister)
    {
        ArgumentNullException.ThrowIfNull(register);
        ArgumentNullException.ThrowIfNull(unregister);
        _register = register;
        _unregister = unregister;
    }

    public event EventHandler? SessionsChanged;

    /// <summary>当前活动会话；发送类 UI 默认指向该会话。</summary>
    public ushort? ActiveSessionId { get; private set; }

    public event EventHandler<ushort?>? ActiveSessionChanged;

    /// <summary>会话状态、统计或收发发生变化，供 UI 侧刷新标签。</summary>
    public event EventHandler? SessionActivityChanged;

    /// <summary>会话写出字节后发出的 TX 帧，供统一时间轴显示收发日志。</summary>
    public event Action<Frame>? FrameSent;

    public IReadOnlyList<SessionHandle> Sessions
    {
        get
        {
            lock (_gate)
            {
                return _sessions.Values.OrderBy(h => h.Id).ToArray();
            }
        }
    }

    /// <summary>切换当前活动会话；传入 null 或不存在会话时忽略。</summary>
    public void SetActiveSession(ushort? id)
    {
        lock (_gate)
        {
            if (id is { } value && !_sessions.ContainsKey(value))
                return;
            if (ActiveSessionId == id)
                return;

            ActiveSessionId = id;
        }

        ActiveSessionChanged?.Invoke(this, id);
    }

    /// <summary>按配置创建并打开会话；只有成功后才提交编号并注册到时间轴。</summary>
    public async ValueTask<SessionHandle> CreateAsync(SessionConfigModel config, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(config);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
        }

        await _createGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
            }

            // 失败路径不消耗编号，保证新进程首个成功会话编号为 1。
            ushort id = _nextId;
            ITransport transport = config.BuildTransport(id);
            Session session = new(id, config.Name, transport, config.BuildFramer());

            try
            {
                await transport.OpenAsync(cancellationToken).ConfigureAwait(false);
                await session.OpenAsync(cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                await session.DisposeAsync().ConfigureAwait(false);
                throw;
            }

            SessionHandle handle = new(id, config.Name, config.Kind, config, transport, session);
            EventHandler<SessionStatsSnapshot> onStats = (_, _) => SessionActivityChanged?.Invoke(this, EventArgs.Empty);
            EventHandler<Exception> onFault = (_, _) => SessionActivityChanged?.Invoke(this, EventArgs.Empty);
            session.StatsChanged += onStats;
            session.Faulted += onFault;
            lock (_gate)
            {
                _sessions.Add(id, handle);
                _statsHandlers[id] = onStats;
                _faultHandlers[id] = onFault;
                _nextId = (ushort)(id + 1);
            }

            _register(session);
            if (ActiveSessionId is null)
                SetActiveSession(id);
            SessionsChanged?.Invoke(this, EventArgs.Empty);
            return handle;
        }
        finally
        {
            _createGate.Release();
        }
    }

    /// <summary>断开当前会话的运行时连接，但保留标签页与配置，便于修改后重新打开。</summary>
    public async ValueTask CloseSessionAsync(ushort id)
    {
        SessionHandle? handle;
        EventHandler<SessionStatsSnapshot>? statsHandler;
        EventHandler<Exception>? faultHandler;
        lock (_gate)
        {
            if (!_sessions.TryGetValue(id, out handle))
                return;

            _statsHandlers.Remove(id, out statsHandler);
            _faultHandlers.Remove(id, out faultHandler);
        }

        if (statsHandler is not null)
            handle.Session.StatsChanged -= statsHandler;
        if (faultHandler is not null)
            handle.Session.Faulted -= faultHandler;

        _unregister(handle.Session);
        await handle.Session.DisposeAsync().ConfigureAwait(false);

        if (ActiveSessionId == id)
            SetActiveSession(null);

        SessionActivityChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>复用已关闭会话的编号与标签，用新配置重建运行时。</summary>
    public async ValueTask<SessionHandle> ReopenAsync(ushort id, SessionConfigModel config, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(config);
        SessionHandle? handle;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_sessions.TryGetValue(id, out handle))
                throw new KeyNotFoundException($"会话 {id} 不存在。");
            if (handle.State != TransportState.Closed)
                throw new InvalidOperationException($"会话 {id} 正在运行，无需重新打开。");
        }

        ITransport transport = config.BuildTransport(id);
        Session session = new(id, config.Name, transport, config.BuildFramer());
        try
        {
            await transport.OpenAsync(cancellationToken).ConfigureAwait(false);
            await session.OpenAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await session.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        handle.ReplaceRuntime(config, transport, session);
        EventHandler<SessionStatsSnapshot> onStats = (_, _) => SessionActivityChanged?.Invoke(this, EventArgs.Empty);
        EventHandler<Exception> onFault = (_, _) => SessionActivityChanged?.Invoke(this, EventArgs.Empty);
        session.StatsChanged += onStats;
        session.Faulted += onFault;
        lock (_gate)
        {
            _statsHandlers[id] = onStats;
            _faultHandlers[id] = onFault;
        }

        _register(session);
        SetActiveSession(id);
        SessionsChanged?.Invoke(this, EventArgs.Empty);
        return handle;
    }

    /// <summary>关闭并移除会话；无论是否打开过都释放全部引用。</summary>
    public async ValueTask RemoveAsync(ushort id)
    {
        SessionHandle? handle;
        EventHandler<SessionStatsSnapshot>? statsHandler;
        EventHandler<Exception>? faultHandler;
        ushort? nextActive = null;
        lock (_gate)
        {
            if (!_sessions.Remove(id, out handle))
            {
                return;
            }

            _statsHandlers.Remove(id, out statsHandler);
            _faultHandlers.Remove(id, out faultHandler);
            if (ActiveSessionId == id)
                nextActive = _sessions.Keys.OrderBy(key => key).FirstOrDefault();
        }

        if (nextActive is { } next)
            SetActiveSession(next);
        else if (ActiveSessionId == id)
            SetActiveSession(null);

        if (statsHandler is not null)
            handle.Session.StatsChanged -= statsHandler;
        if (faultHandler is not null)
            handle.Session.Faulted -= faultHandler;

        _unregister(handle.Session);
        await handle.Session.DisposeAsync().ConfigureAwait(false);
        SessionsChanged?.Invoke(this, EventArgs.Empty);
    }

    public SessionHandle? Find(ushort id)
    {
        lock (_gate)
        {
            return _sessions.GetValueOrDefault(id);
        }
    }

    /// <summary>向指定会话写入字节；经 ITransport.WriteAsync，调用方不需阻塞 UI 线程。</summary>
    public async ValueTask<int> SendAsync(ushort id, ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default)
    {
        SessionHandle? handle = Find(id);
        if (handle is null)
        {
            throw new KeyNotFoundException($"会话 {id} 不存在或已关闭。");
        }

        int written = await handle.Transport.WriteAsync(data, cancellationToken).ConfigureAwait(false);
        handle.RecordWrite(written);

        ReadOnlyMemory<byte> payload = written == data.Length ? data : data[..written];
        FrameSent?.Invoke(new Frame(
            ToNs(Stopwatch.GetTimestamp()),
            id,
            Direction.Tx,
            FrameFlags.None,
            payload.ToArray()));
        SessionActivityChanged?.Invoke(this, EventArgs.Empty);
        return written;
    }

    private static ulong ToNs(long ticks)
    {
        long frequency = Stopwatch.Frequency;
        return (ulong)(ticks / frequency) * 1_000_000_000UL +
               (ulong)(ticks % frequency) * 1_000_000_000UL / (ulong)frequency;
    }

    public async ValueTask DisposeAsync()
    {
        ushort[] ids;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            ids = _sessions.Keys.ToArray();
        }

        foreach (ushort id in ids)
        {
            await RemoveAsync(id).ConfigureAwait(false);
        }

        _createGate.Dispose();
    }
}
