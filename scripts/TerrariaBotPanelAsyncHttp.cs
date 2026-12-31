using System;
using System.IO;
using System.Net;
using System.Text;
using System.Threading.Tasks;

public sealed class TerrariaBotPanelHttpResult
{
    public int StatusCode { get; private set; }
    public string Body { get; private set; }
    public string Error { get; private set; }

    public TerrariaBotPanelHttpResult(int statusCode, string body, string error)
    {
        StatusCode = statusCode;
        Body = body ?? String.Empty;
        Error = error ?? String.Empty;
    }
}

public static class TerrariaBotPanelAsyncHttp
{
    public static Task<TerrariaBotPanelHttpResult> GetAsync(string url, int timeoutMilliseconds)
    {
        return Task.Run<TerrariaBotPanelHttpResult>(async delegate
        {
            HttpWebRequest request = null;
            try
            {
#pragma warning disable SYSLIB0014
                request = (HttpWebRequest)WebRequest.Create(url);
#pragma warning restore SYSLIB0014
                request.Method = "GET";
                request.Timeout = Math.Max(250, timeoutMilliseconds);
                request.ReadWriteTimeout = Math.Max(250, timeoutMilliseconds);
                request.KeepAlive = false;
                request.Proxy = null;

                Task<WebResponse> responseTask = request.GetResponseAsync();
                Task timeoutTask = Task.Delay(Math.Max(250, timeoutMilliseconds));
                Task completed = await Task.WhenAny(responseTask, timeoutTask).ConfigureAwait(false);
                if (completed != responseTask)
                {
                    request.Abort();
                    try { await responseTask.ConfigureAwait(false); } catch { }
                    return new TerrariaBotPanelHttpResult(0, String.Empty, "Request timed out.");
                }

                using (WebResponse response = await responseTask.ConfigureAwait(false))
                using (Stream stream = response.GetResponseStream())
                using (StreamReader reader = new StreamReader(stream ?? Stream.Null, Encoding.UTF8, true))
                {
                    int status = (int)((HttpWebResponse)response).StatusCode;
                    return new TerrariaBotPanelHttpResult(status, reader.ReadToEnd(), String.Empty);
                }
            }
            catch (WebException ex)
            {
                string body = String.Empty;
                int status = 0;
                try
                {
                    using (WebResponse response = ex.Response)
                    {
                        if (response != null)
                        {
                            HttpWebResponse http = response as HttpWebResponse;
                            if (http != null) status = (int)http.StatusCode;
                            using (Stream stream = response.GetResponseStream())
                            using (StreamReader reader = new StreamReader(stream ?? Stream.Null, Encoding.UTF8, true))
                                body = reader.ReadToEnd();
                        }
                    }
                }
                catch { }
                return new TerrariaBotPanelHttpResult(status, body, ex.Message);
            }
            catch (Exception ex)
            {
                return new TerrariaBotPanelHttpResult(0, String.Empty, ex.Message);
            }
            finally
            {
                if (request != null)
                {
                    try { request.Abort(); } catch { }
                }
            }
        });
    }
}
