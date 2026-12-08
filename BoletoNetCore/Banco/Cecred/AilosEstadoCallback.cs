#nullable enable

using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Security.Cryptography;

namespace BoletoNetCore
{
    /// <summary>
    /// O token do cooperado Ailos chega por callback (POST no webhook do serviço), com o <c>state</c> que
    /// mandamos no pedido do JWT. Antes o state era o id da conta e o webhook aceitava qualquer state, sem
    /// autenticação: qualquer um gravava um token para qualquer conta. Agora cada pedido leva um nonce
    /// aleatório guardado aqui com a conta e uma validade; o webhook só aceita o token de um nonce pendente
    /// e o consome (uma vez só).
    ///
    /// O nonce tem 22 caracteres base64url (128 bits): o limite de tamanho do state no Ailos não é
    /// documentado, e o id da conta que ia antes já tinha por volta de 30.
    ///
    /// Fica em memória, como o próprio token (TokenCache): com mais de uma réplica o callback precisa
    /// cair no pod que fez o pedido, o que já valia antes para o token.
    /// </summary>
    public static class AilosEstadoCallback
    {
        /// <summary>
        /// Cobre o login automático (segundos) e o manual, em que o usuário abre o link de login do
        /// Ailos que a tela mostra e o callback só chega quando ele entra.
        /// </summary>
        public static readonly TimeSpan Validade = TimeSpan.FromMinutes(30);

        private static readonly ConcurrentDictionary<string, (string Conta, DateTime ExpiraUtc)> Pendentes = new();

        /// <summary>Cria o state de um pedido de token da conta.</summary>
        public static string Novo(string conta, DateTime? agoraUtc = null)
        {
            if (string.IsNullOrEmpty(conta))
                throw new ArgumentException("conta sem id", nameof(conta));
            DateTime agora = agoraUtc ?? DateTime.UtcNow;
            Limpar(agora);
            string state = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16))
                .TrimEnd('=').Replace('+', '-').Replace('/', '_');
            Pendentes[state] = (conta, agora + Validade);
            return state;
        }

        /// <summary>
        /// Conta do pedido que gerou o state, se ele está pendente e dentro da validade; o state deixa de
        /// valer na primeira chamada. Null se desconhecido, já usado ou vencido.
        /// </summary>
        public static string? Consumir(string? state, DateTime? agoraUtc = null)
        {
            if (string.IsNullOrEmpty(state) || !Pendentes.TryRemove(state, out var pendente))
                return null;
            return pendente.ExpiraUtc > (agoraUtc ?? DateTime.UtcNow) ? pendente.Conta : null;
        }

        private static void Limpar(DateTime agora)
        {
            foreach (var item in Pendentes.Where(p => p.Value.ExpiraUtc <= agora).ToList())
                Pendentes.TryRemove(item.Key, out _);
        }
    }
}
