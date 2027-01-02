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

    public ConnectionKind Kind { get; private set; }

    public SessionConfigModel Config { get; private set; }

    public ITransport Transport { get; private set; }

    public Session Session { get; private set; }

    internal bool IsRegistered { get; set; }

    internal void ReplaceRuntime(SessionConfigModel config, ITransport transport, Session session)
    {
        Config = config;
        Transport = transport;
        Session = session;
        Name = config.Name;
        Kind = config.Kind;
        Interlocked.Exchange(ref _txCount, 0);
    }

    /// <summary>保存会话当前编辑中的配置副本（切换标签或运行时发布主题变更时使用）。</summary>
    public void UpdateConfig(SessionConfigModel config) => Config = config;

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

    private bool _paused;

    /// <summary>全局暂停数据采集：为 true 时所有会话的读循环丢弃新帧，RX 计数与显示一起冻结。</summary>
    public bool IsPaused
    {
        get => _paused;
        set
        {
            _paused = value;
            foreach (SessionHandle handle in Sessions)
                handle.Session.IsPaused = value;
        }
    }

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

    /// <summary>创建一个未打开的占位会话标签，供启动默认标签与“➕”新增会话使用。</summary>
    public SessionHandle CreateClosedSession(SessionConfigModel config)
    {
        ArgumentNullException.ThrowIfNull(config);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
        }

        ushort id;
        SessionHandle handle;
        EventHandler<SessionStatsSnapshot> onStats;
        EventHandler<Exception> onFault;
        lock (_gate)
        {
            id = _nextId;
            ITransport transport = config.BuildTransport(id);
            Session session = new(id, config.Name, transport, config.BuildFramer()) { IsPaused = _paused };
            handle = new SessionHandle(id, config.Name, config.Kind, config, transport, session);
            onStats = (_, _) => SessionActivityChanged?.Invoke(this, EventArgs.Empty);
            onFault = (_, _) => SessionActivityChanged?.Invoke(this, EventArgs.Empty);
            session.StatsChanged += onStats;
            session.Faulted += onFault;
            _sessions.Add(id, handle);
            _statsHandlers[id] = onStats;
            _faultHandlers[id] = onFault;
            _nextId = (ushort)(id + 1);
        }

        if (ActiveSessionId is null)
            SetActiveSession(id);
        SessionsChanged?.Invoke(this, EventArgs.Empty);
        return handle;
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
            Session session = new(id, config.Name, transport, config.BuildFramer()) { IsPaused = _paused };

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
            handle.IsRegistered = true;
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

        if (handle.IsRegistered)
        {
            handle.IsRegistered = false;
            _unregister(handle.Session);
        }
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
        session.IsPaused = _paused;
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
        handle.IsRegistered = true;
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

        if (handle.IsRegistered)
        {
            handle.IsRegistered = false;
            _unregister(handle.Session);
        }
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

    /// <summary>设置会话的 MQTT 发布主题，运行时立即生效并随会话配置保留。</summary>
    public void SetPublishTopic(ushort id, string topic)
    {
        SessionHandle? handle = Find(id);
        if (handle is null)
            return;

        handle.Config.MqttPublishTopic = topic;
        if (handle.Transport is MqttTransport mqtt)
            mqtt.PublishTopic = topic;
    }

    public string GetPublishTopic(ushort id) => Find(id) is { } handle
        ? handle.Transport is MqttTransport mqtt ? mqtt.PublishTopic : handle.Config.MqttPublishTopic
        : string.Empty;

    /// <summary>设置会话的 MQTT 发布 QoS，运行时立即生效并随会话配置保留。</summary>
    public void SetPublishQos(ushort id, int qos)
    {
        SessionHandle? handle = Find(id);
        if (handle is null)
            return;

        handle.Config.MqttPublishQos = qos;
        if (handle.Transport is MqttTransport mqtt)
            mqtt.PublishQos = qos;
    }

    public int GetPublishQos(ushort id) => Find(id) is { } handle
        ? handle.Transport is MqttTransport mqtt ? mqtt.PublishQos : handle.Config.MqttPublishQos ?? handle.Config.MqttQos
        : 1;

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
