using System;
using System.IO;
using System.Net;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace LapDance
{
    internal sealed class OverlayPageServer : IDisposable
    {
        internal const string Address = "http://127.0.0.1:48175/";
        private readonly HttpListener listener = new HttpListener();
        private readonly JavaScriptSerializer serializer = new JavaScriptSerializer();
        private readonly byte[] page;
        private volatile byte[] state;
        private string json;

        internal OverlayPageServer(OverlaySnapshot initial)
        {
            using (Stream resource = Assembly.GetExecutingAssembly().GetManifestResourceStream("LapDance.Overlay"))
            {
                if (resource == null) throw new IOException("Overlay page resource unavailable.");
                using (var output = new MemoryStream())
                {
                    resource.CopyTo(output);
                    page = output.ToArray();
                }
            }
            Publish(initial);
            listener.Prefixes.Add(Address);
            try { listener.Start(); }
            catch { listener.Close(); throw; }
            Task.Run((Func<Task>)Serve);
        }

        internal void Publish(OverlaySnapshot snapshot)
        {
            string next = serializer.Serialize(snapshot);
            if (json == next) return;
            json = next;
            state = Encoding.UTF8.GetBytes(json);
        }

        private async Task Serve()
        {
            while (listener.IsListening)
            {
                HttpListenerContext client;
                try { client = await listener.GetContextAsync().ConfigureAwait(false); }
                catch (HttpListenerException) { break; }
                catch (ObjectDisposedException) { break; }
                using (HttpListenerResponse response = client.Response)
                {
                    try { Reply(client.Request, response); }
                    catch (HttpListenerException) { }
                    catch (ObjectDisposedException) { }
                    catch (IOException) { }
                }
            }
        }

        private void Reply(HttpListenerRequest request, HttpListenerResponse response)
        {
            if (request.HttpMethod != "GET")
            {
                response.StatusCode = 405;
                return;
            }
            if (!request.IsLocal || request.UserHostName != "127.0.0.1:48175")
            {
                response.StatusCode = 403;
                return;
            }
            byte[] data;
            switch (request.Url.AbsolutePath)
            {
                case "/":
                    data = page;
                    response.ContentType = "text/html; charset=utf-8";
                    break;
                case "/state.json":
                    data = state;
                    response.ContentType = "application/json; charset=utf-8";
                    break;
                default:
                    response.StatusCode = 404;
                    return;
            }
            response.Headers["Cache-Control"] = "no-store";
            response.Headers["X-Content-Type-Options"] = "nosniff";
            response.Headers["Cross-Origin-Resource-Policy"] = "same-origin";
            response.Headers["Content-Security-Policy"] = "default-src 'none'; style-src 'unsafe-inline'; script-src 'unsafe-inline'; connect-src 'self'; frame-ancestors 'none'";
            response.ContentLength64 = data.Length;
            response.OutputStream.Write(data, 0, data.Length);
        }

        public void Dispose() { listener.Close(); }
    }
}
