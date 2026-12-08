using System.Collections.Concurrent;
using System;
using System.Linq;

namespace BoletoNetCore
{
    /// <summary>
    /// Classe responsável por salvar tokens para uso posterior
    /// Implementada para suportar o token por webhook do banco Cecred
    /// </summary>
    public class TokenCache : IDisposable
    {
        private static ConcurrentDictionary<string, TokenInfo> _tokenCache;

        public TokenCache()
        {
            if (_tokenCache == null) _tokenCache = new ConcurrentDictionary<string, TokenInfo>();
        }

        /// <summary>
        /// Chave de cache de token de uma conta: o id da conta no banco mais uma impressão digital
        /// (SHA-256) das credenciais. Um processo atende várias empresas com o mesmo banco, e o id
        /// sozinho pode repetir (vem sem subdomínio em algumas chamadas); com a impressão digital, conta
        /// com outra credencial nunca recebe o token de outra. O segredo não fica na chave em claro.
        /// </summary>
        public static string ChaveDaConta(IBancoOnlineRest banco, string prefixo)
        {
            using var sha = System.Security.Cryptography.SHA256.Create();
            void Somar(byte[] bytes)
            {
                byte[] tamanho = BitConverter.GetBytes(bytes.Length);
                sha.TransformBlock(tamanho, 0, tamanho.Length, null, 0);
                sha.TransformBlock(bytes, 0, bytes.Length, null, 0);
            }
            Somar(System.Text.Encoding.UTF8.GetBytes(banco.Homologacao ? "H" : "P"));
            Somar(System.Text.Encoding.UTF8.GetBytes(banco.ChaveApi ?? ""));
            Somar(System.Text.Encoding.UTF8.GetBytes(banco.SecretApi ?? ""));
            Somar(banco.Certificado ?? Array.Empty<byte>());
            Somar(System.Text.Encoding.UTF8.GetBytes(banco.CertificadoSenha ?? ""));
            Somar(banco.PrivateKey ?? Array.Empty<byte>());
            sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
            return $"{prefixo}|{banco.Id}|{Convert.ToHexString(sha.Hash).Substring(0, 32)}";
        }

        private class TokenInfo
        {
            public string Token { get; set; }
            public DateTime Expiration { get; set; }
        }

        public void AddOrUpdateToken(string id, string token, DateTime expiration)
        {
            var tokenInfo = new TokenInfo
            {
                Token = token,
                Expiration = expiration
            };

            _tokenCache.AddOrUpdate(id, tokenInfo, (key, existingVal) => tokenInfo);
        }

        public string GetToken(string id)
        {
            if (_tokenCache.TryGetValue(id, out TokenInfo tokenInfo))
                if (tokenInfo.Expiration > DateTime.Now)
                    return tokenInfo.Token;
                else
                    RemoveToken(id);

            return null;
        }

        public void RemoveToken(string id)
        {
            _tokenCache.TryRemove(id, out _);
        }

        public void CleanExpiredTokens()
        {
            var expiredTokens = _tokenCache.Where(x => x.Value.Expiration <= DateTime.Now).Select(x => x.Key).ToList();

            foreach (var id in expiredTokens)
                RemoveToken(id);
        }

        public void Dispose()
        {
            CleanExpiredTokens();
        }
    }
}
