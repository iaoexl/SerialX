using System.Buffers;
using System.Reflection;
using System.Security.Cryptography.X509Certificates;
using MQTTnet;
using MQTTnet.Adapter;
using MQTTnet.Channel;
using MQTTnet.Diagnostics.Logger;
using MQTTnet.Formatter;
using MQTTnet.Implementations;
using MQTTnet.Packets;
using MQTTnet.Protocol;

namespace SerialX.Core.Transport;

/// <summary>
/// 容忍部分 IoT broker 在 MQTT 5.0 CONNACK 中返回非法的 Maximum QoS = 2（规范要求 0 或 1）。
/// MQTTX 等客户端会忽略该值，但 MQTTnet 5.2 在 <see cref="MqttV5PropertiesReader"/> 解码阶段即抛
/// <c>Unexpected Maximum QoS value: 2</c>。本适配器在底层字节流仅把首个 CONNACK 包内的
/// Maximum QoS 属性（0x24）从 2 归一化为 1，其余字节与后续报文完全不动，
/// 使 SerialX 能与 MQTTX 一样使用 MQTT 5.0 协议连接。
/// </summary>
internal sealed class LenientMqttClientAdapterFactory : IMqttClientAdapterFactory
{
    private readonly MqttClientAdapterFactory _inner = new();

    public IMqttChannelAdapter CreateClientAdapter(
        MqttClientOptions options,
        MqttPacketInspector packetInspector,
        IMqttNetLogger logger)
    {
        IMqttChannelAdapter adapter = _inner.CreateClientAdapter(options, packetInspector, logger);
        FieldInfo? field = typeof(MqttChannelAdapter).GetField(
            "_channel", BindingFlags.NonPublic | BindingFlags.Instance);
        if (field?.GetValue(adapter) is IMqttChannel channel)
            field.SetValue(adapter, new ConnAckNormalizingChannel(channel));
        return adapter;
    }
}

/// <summary>仅对首个 CONNACK 字节流做 Maximum QoS 归一化的通道包装。</summary>
internal sealed class ConnAckNormalizingChannel(IMqttChannel inner) : IMqttChannel
{
    private const byte ConnAckPacketType = 0x20;
    private readonly Queue<byte> _pending = new();
    private readonly List<byte> _connAck = new();
    private bool _connAckDone;
    private int _connAckTotal = -1;

    public X509Certificate2? ClientCertificate => inner.ClientCertificate;
    public System.Net.EndPoint? RemoteEndPoint => inner.RemoteEndPoint;
    public System.Net.EndPoint? LocalEndPoint => inner.LocalEndPoint;
    public bool IsSecureConnection => inner.IsSecureConnection;

    public Task ConnectAsync(CancellationToken cancellationToken) => inner.ConnectAsync(cancellationToken);
    public Task DisconnectAsync(CancellationToken cancellationToken) => inner.DisconnectAsync(cancellationToken);
    public Task WriteAsync(ReadOnlySequence<byte> buffer, bool isEndOfPacket, CancellationToken cancellationToken) =>
        inner.WriteAsync(buffer, isEndOfPacket, cancellationToken);
    public void Dispose() => inner.Dispose();

    public async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        if (count == 0)
            return 0;

        while (_pending.Count == 0)
        {
            byte[] chunk = new byte[Math.Max(count, 4096)];
            int read = await inner.ReadAsync(chunk, 0, chunk.Length, cancellationToken).ConfigureAwait(false);
            if (read <= 0)
                return 0;

            if (_connAckDone)
            {
                for (int i = 0; i < read; i++)
                    _pending.Enqueue(chunk[i]);
                continue;
            }

            for (int i = 0; i < read; i++)
            {
                _connAck.Add(chunk[i]);
                if (_connAck.Count >= 2 && _connAckTotal < 0)
                {
                    int multiplier = 1, remaining = 0, index = 1;
                    while (index < _connAck.Count)
                    {
                        byte b = _connAck[index++];
                        remaining += (b & 0x7F) * multiplier;
                        if ((b & 0x80) == 0)
                        {
                            _connAckTotal = index + remaining;
                            break;
                        }

                        multiplier *= 128;
                    }
                }

                if (_connAckTotal > 0 && _connAck.Count >= _connAckTotal)
                {
                    if (_connAck[0] == ConnAckPacketType)
                        NormalizeConnAck(_connAck, _connAckTotal);

                    foreach (byte b in _connAck)
                        _pending.Enqueue(b);
                    _connAckDone = true;
                }
            }
        }

        int take = Math.Min(count, _pending.Count);
        for (int i = 0; i < take; i++)
            buffer[offset + i] = _pending.Dequeue();
        return take;
    }

    /// <summary>将 CONNACK 属性区中的 Maximum QoS（0x24）= 2 改写为 1，返回是否发生修改。</summary>
    internal static bool NormalizeConnAck(List<byte> packet, int totalLength)
    {
        if (packet.Count < totalLength || totalLength < 7 || packet[0] != ConnAckPacketType)
            return false;

        // 固定头：包类型(1) + 剩余长度(变长)
        int multiplier = 1, index = 1;
        while (index < totalLength)
        {
            byte b = packet[index++];
            if ((b & 0x80) == 0)
                break;
            multiplier *= 128;
        }

        // 可变头：连接确认标志(1) + 原因码(1)
        index += 2;

        // 属性长度(变长)
        int propertiesLength = 0;
        multiplier = 1;
        while (index < totalLength)
        {
            byte b = packet[index++];
            propertiesLength += (b & 0x7F) * multiplier;
            if ((b & 0x80) == 0)
                break;
            multiplier *= 128;
        }

        int propertiesEnd = Math.Min(totalLength, index + propertiesLength);
        for (int i = index; i < propertiesEnd; i++)
        {
            byte id = packet[i];
            int valueStart = i + 1;

            // 0x24 = Maximum QoS，1 字节值（规范只允许 0/1）
            if (id == 0x24 && valueStart < propertiesEnd)
            {
                if (packet[valueStart] == (byte)MqttQualityOfServiceLevel.ExactlyOnce)
                {
                    packet[valueStart] = (byte)MqttQualityOfServiceLevel.AtLeastOnce;
                    return true;
                }

                return false;
            }

            int valueLen = id switch
            {
                // 单字节属性：Payload Format / Request Problem / Request Response /
                // Maximum QoS / Retain Available / Wildcard/SubscriptionId/Shared Subscription Available
                0x01 or 0x17 or 0x19 or 0x24 or 0x25 or 0x27 or 0x28 or 0x29 => 1,
                // 双字节整数属性
                0x13 or 0x21 or 0x23 => 2,
                // 四字节整数属性
                0x02 or 0x11 or 0x18 or 0x22 => 4,
                // 0x0B = Subscription Identifier：可变字节整数
                0x0B => -3,
                // 0x26 = User Property：两个带 2 字节长度前缀的字符串
                0x26 => -2,
                // 其余为带 2 字节长度前缀的 UTF-8 字符串 / 二进制数据
                _ => -1,
            };

            if (valueLen > 0)
            {
                i = valueStart + valueLen - 1;
                continue;
            }

            if (valueLen == -3)
            {
                int p = valueStart;
                while (p < propertiesEnd && (packet[p] & 0x80) != 0)
                    p++;
                i = p;
                continue;
            }

            if (valueStart + 1 >= propertiesEnd)
                return false;
            int len = (packet[valueStart] << 8) | packet[valueStart + 1];
            int next = valueStart + 2 + len;
            if (valueLen == -2 && next + 2 <= propertiesEnd)
                next += 2 + ((packet[next] << 8) | packet[next + 1]);
            i = next - 1;
        }

        return false;
    }
}
