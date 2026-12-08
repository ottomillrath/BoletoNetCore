using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;

namespace BoletoNetCore
{
    /// <summary>
    /// Helper class para facilitar o logging de requisições HTTP
    /// </summary>
    public static class HttpLoggingHelper
    {
        /// <summary>
        /// Valor que vai no log no lugar de um header com credencial. O log segue para o service_log
        /// (Kafka): o Authorization do banco (Bearer, Basic, token fixo do PagBank) não pode ir junto.
        /// </summary>
        public const string ValorMascarado = "***";

        private static readonly string[] PartesDeHeaderSensivel = { "authorization", "secret", "token", "api-key", "apikey", "password", "cookie" };

        public static bool HeaderSensivel(string nome)
        {
            string n = (nome ?? "").ToLowerInvariant();
            return PartesDeHeaderSensivel.Any(p => n.Contains(p));
        }

        public static string MascararSeSensivel(string nome, string valor) => HeaderSensivel(nome) ? ValorMascarado : valor;

        private static readonly string[] PartesDeCampoSensivel =
        {
            "token", "secret", "password", "senha", "apikey", "api_key", "api-key", "assertion", "authorization", "private_key", "privatekey",
        };

        /// <summary>
        /// Campo de corpo (JSON ou formulário) ou de query string que carrega credencial: client_secret e
        /// client_assertion do pedido de token, access_token/refresh_token/id_token da resposta.
        /// </summary>
        public static bool CampoSensivel(string nome)
        {
            string n = (nome ?? "").ToLowerInvariant();
            return PartesDeCampoSensivel.Any(p => n.Contains(p));
        }

        /// <summary>
        /// Corpo para o log: JSON sai formatado com os campos sensíveis (em qualquer nível) trocados por
        /// <see cref="ValorMascarado"/>; formulário (a=b&amp;c=d) também; outro texto sai como veio.
        /// </summary>
        public static string MascararCorpo(string corpo)
        {
            if (string.IsNullOrWhiteSpace(corpo))
                return corpo ?? "";
            string t = corpo.Trim();
            // corpo que é só um JWT (o Ailos devolve o JWT do cooperado cru, com ou sem aspas)
            if (PareceJwt(t.Trim('"')))
                return ValorMascarado;
            if (t.StartsWith("{") || t.StartsWith("["))
            {
                try
                {
                    var json = Newtonsoft.Json.Linq.JToken.Parse(corpo);
                    foreach (var prop in ((Newtonsoft.Json.Linq.JContainer)json).Descendants().OfType<Newtonsoft.Json.Linq.JProperty>().ToList())
                        if (CampoSensivel(prop.Name))
                            prop.Value = ValorMascarado;
                    return json.ToString();
                }
                catch (Newtonsoft.Json.JsonException)
                {
                    return corpo;
                }
            }
            if (!t.Contains("=") || t.Any(char.IsWhiteSpace))
                return corpo;
            return MascararFormulario(t);
        }

        private static readonly System.Text.RegularExpressions.Regex Jwt =
            new(@"^eyJ[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+\.[A-Za-z0-9_-]*$", System.Text.RegularExpressions.RegexOptions.Compiled);

        private static bool PareceJwt(string texto) => Jwt.IsMatch(texto);

        private static string MascararFormulario(string pares) =>
            string.Join("&", pares.Split('&').Select(par =>
            {
                int i = par.IndexOf('=');
                if (i < 0)
                    return par;
                string nome;
                try { nome = Uri.UnescapeDataString(par.Substring(0, i).Replace('+', ' ')); }
                catch (UriFormatException) { nome = par.Substring(0, i); }
                return CampoSensivel(nome) ? par.Substring(0, i + 1) + ValorMascarado : par;
            }));

        /// <summary>URL para o log, com os parâmetros sensíveis da query string mascarados.</summary>
        public static string MascararUrl(string url)
        {
            if (string.IsNullOrEmpty(url))
                return url ?? "";
            int q = url.IndexOf('?');
            if (q < 0)
                return url;
            int h = url.IndexOf('#', q);
            string query = h < 0 ? url.Substring(q + 1) : url.Substring(q + 1, h - q - 1);
            string resto = h < 0 ? "" : url.Substring(h);
            return url.Substring(0, q + 1) + MascararFormulario(query) + resto;
        }

        /// <summary>
        /// Cria um HttpLogData a partir de HttpRequestMessage e HttpResponseMessage
        /// </summary>
        public static async Task<HttpLogData> CreateLogDataAsync(
            IBancoOnlineRest banco,
            string operacao,
            HttpRequestMessage request,
            HttpResponseMessage response,
            DateTime requestTimestamp,
            long elapsedMilliseconds)
        {
            var requestBody = "";
            if (request.Content != null)
            {
                try
                {
                    requestBody = MascararCorpo(await request.Content.ReadAsStringAsync());
                }
                catch
                {
                    requestBody = "";
                }

            }

            var responseBody = "";
            if (response.Content != null)
            {
                try
                {
                    responseBody = MascararCorpo(await response.Content.ReadAsStringAsync());
                }
                catch
                {
                    responseBody = "";
                }
            }

            var requestHeaders = new Dictionary<string, string>();
            foreach (var header in request.Headers)
            {
                requestHeaders[header.Key] = MascararSeSensivel(header.Key, string.Join(", ", header.Value));
            }
            if (request.Content != null && request.Content.Headers != null)
            {
                foreach (var header in request.Content.Headers)
                {
                    requestHeaders[header.Key] = string.Join(", ", header.Value);
                }
            }

            var responseHeaders = new Dictionary<string, string>();
            foreach (var header in response.Headers)
            {
                responseHeaders[header.Key] = MascararSeSensivel(header.Key, string.Join(", ", header.Value));
            }
            if (response.Content != null && response.Content.Headers != null)
            {
                foreach (var header in response.Content.Headers)
                {
                    responseHeaders[header.Key] = string.Join(", ", header.Value);
                }
            }

            var url = request.RequestUri?.ToString() ?? "";
            // Se for uma URL relativa, usar a OriginalString
            if (!string.IsNullOrEmpty(url) && request.RequestUri != null && !request.RequestUri.IsAbsoluteUri)
            {
                // Para URLs relativas, usar a OriginalString
                // A URL completa será construída pelo HttpClient usando BaseAddress
                url = request.RequestUri.OriginalString;
            }
            url = MascararUrl(url);

            return new HttpLogData
            {
                BancoId = banco.Id,
                BancoNome = banco.Nome,
                Operacao = operacao,
                Request = new HttpRequestLogData
                {
                    Url = url,
                    Method = request.Method.ToString(),
                    Headers = requestHeaders,
                    Body = requestBody,
                    RequestTimestamp = requestTimestamp
                },
                Response = new HttpResponseLogData
                {
                    StatusCode = (int)response.StatusCode,
                    StatusMessage = response.ReasonPhrase ?? response.StatusCode.ToString(),
                    Headers = responseHeaders,
                    Body = responseBody,
                    ResponseTimestamp = DateTime.UtcNow,
                    ElapsedMilliseconds = elapsedMilliseconds
                },
                Sucesso = response.IsSuccessStatusCode,
                Erro = response.IsSuccessStatusCode ? null : $"{response.StatusCode}: {response.ReasonPhrase}"
            };
        }

        /// <summary>
        /// Executa uma requisição HTTP e registra automaticamente o log através do delegate HttpLoggingCallback
        /// </summary>
        public static async Task<HttpResponseMessage> SendWithLoggingAsync(
            this IBancoOnlineRest banco,
            HttpClient httpClient,
            HttpRequestMessage request,
            string operacao)
        {
            var requestTimestamp = DateTime.UtcNow;
            var stopwatch = Stopwatch.StartNew();

            try
            {
                var response = await httpClient.SendAsync(request);
                stopwatch.Stop();

                // Criar log data
                var logData = await CreateLogDataAsync(banco, operacao, request, response, requestTimestamp, stopwatch.ElapsedMilliseconds);

                // Chamar delegate se configurado
                if (banco.HttpLoggingCallback != null)
                {
                    try
                    {
                        await banco.HttpLoggingCallback(logData);
                    }
                    catch (Exception ex)
                    {
                        // Logar erro sem interromper o fluxo principal
                        System.Diagnostics.Debug.WriteLine($"Erro ao executar HttpLoggingCallback: {ex.Message}");
                    }
                }

                return response;
            }
            catch (Exception ex)
            {
                stopwatch.Stop();

                // Em caso de exceção, criar um log com erro
                var errorResponse = new HttpResponseMessage(System.Net.HttpStatusCode.InternalServerError)
                {
                    ReasonPhrase = ex.Message
                };

                var logData = await CreateLogDataAsync(banco, operacao, request, errorResponse, requestTimestamp, stopwatch.ElapsedMilliseconds);
                logData.Sucesso = false;
                logData.Erro = ex.ToString();

                // Chamar delegate se configurado
                if (banco.HttpLoggingCallback != null)
                {
                    try
                    {
                        await banco.HttpLoggingCallback(logData);
                    }
                    catch
                    {
                        // Ignorar erros de logging em caso de exceção
                    }
                }

                throw;
            }
        }
    }
}

