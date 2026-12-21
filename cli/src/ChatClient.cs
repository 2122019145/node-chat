using System;
using System.Collections.Generic;

namespace NodeChat
{
    /// <summary>与服务端的一条会话：认证 + 请求/响应 + 被动收帧</summary>
    internal sealed class ChatClient : IDisposable
    {
        private LineSocket _sock;
        private int _seq;

        public string Me { get; private set; }

        public void Connect(string host, int port, int connectTimeoutMs)
        {
            _sock = new LineSocket(host, port, connectTimeoutMs);
        }

        /// <summary>认证；失败抛 ChatException</summary>
        public Dictionary<string, object> Auth(string user, string password, int timeoutMs)
        {
            _sock.WriteLine(Protocol.Frame(Protocol.AUTH,
                Protocol.Data("username", user, "password", password), "auth"));

            while (true)
            {
                string line = _sock.ReadLine(timeoutMs);
                if (line == null) throw new ChatClosedException("服务端关闭了连接（认证阶段）");
                Dictionary<string, object> f = AsFrame(line);
                if (f == null) continue;
                string type = Json.S(f, "type");
                Dictionary<string, object> data = Json.Obj(Get(f, "data"));

                if (type == Protocol.AUTH_ERR)
                {
                    string msg = Json.S(data, "message");
                    throw new ChatException("auth_failed", msg.Length > 0 ? msg : "认证失败");
                }
                if (type == Protocol.AUTH_OK)
                {
                    Me = Json.S(data, "user");
                    return data;
                }
                // system / presence 等非认证帧忽略
            }
        }

        /// <summary>
        /// 发一条请求并等待响应。
        /// 默认按 id 匹配；个别帧（如 pong）服务端不带 id，可传 expectType 按类型匹配。
        /// </summary>
        public Dictionary<string, object> Request(string type, Dictionary<string, object> data, int timeoutMs,
                                                  string expectType = null)
        {
            string id = "c" + (++_seq) + "_" + DateTime.Now.Ticks.ToString("x");
            _sock.WriteLine(Protocol.Frame(type, data, id));

            while (true)
            {
                string line = _sock.ReadLine(timeoutMs);
                if (line == null) throw new ChatClosedException("服务端关闭了连接");
                Dictionary<string, object> f = AsFrame(line);
                if (f == null) continue;

                string frameType = Json.S(f, "type");
                bool matched = !string.IsNullOrEmpty(expectType)
                    ? string.Equals(frameType, expectType, StringComparison.Ordinal)
                    : string.Equals(Json.S(f, "id"), id, StringComparison.Ordinal);
                if (!matched) continue;

                Dictionary<string, object> payload = Json.Obj(Get(f, "data")) ?? new Dictionary<string, object>();
                if (frameType == Protocol.ERROR)
                {
                    string msg = Json.S(payload, "message");
                    throw new ChatException(Json.S(payload, "code"), msg.Length > 0 ? msg : "服务端返回错误");
                }
                return payload;
            }
        }

        /// <summary>只发不收（join/leave/ping 之类不关心结果时用）</summary>
        private void Send(string type, Dictionary<string, object> data)
        {
            _sock.WriteLine(Protocol.Frame(type, data, null));
        }

        /// <summary>读一帧；超时返回 null，连接关闭抛异常</summary>
        public Dictionary<string, object> ReadFrame(int timeoutMs)
        {
            string line = _sock.ReadLine(timeoutMs);
            if (line == null) throw new ChatClosedException("服务端关闭了连接");
            return AsFrame(line);
        }

        public void Dispose()
        {
            try { Send(Protocol.QUIT, null); } catch { }
            if (_sock != null) _sock.Dispose();
        }

        private static object Get(Dictionary<string, object> d, string key)
        {
            object v;
            return d != null && d.TryGetValue(key, out v) ? v : null;
        }

        private static Dictionary<string, object> AsFrame(string line)
        {
            if (string.IsNullOrEmpty(line)) return null;
            try { return Json.Obj(Json.Parse(line)); }
            catch { return null; }
        }
    }
}
