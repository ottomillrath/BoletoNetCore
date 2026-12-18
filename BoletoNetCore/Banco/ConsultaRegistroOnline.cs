#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BoletoNetCore
{
    /// <summary>Situação de um boleto no banco, para reconciliação.</summary>
    public enum SituacaoRegistro
    {
        /// <summary>O banco respondeu e não há boleto com esse identificador.</summary>
        NaoEncontrado,
        Aberto,
        Pago,
        Baixado,
        /// <summary>O banco respondeu com uma situação que não sabemos ler; ver Detalhe.</summary>
        Desconhecida,
    }

    public sealed class ConsultaRegistro
    {
        public SituacaoRegistro Situacao { get; init; }
        /// <summary>Quantos boletos do banco casaram (mais de um = duplicata no banco).</summary>
        public int Encontrados { get; init; }
        /// <summary>Nosso número no banco (no Sicoob V3 é o banco que dá).</summary>
        public string NossoNumeroBanco { get; init; } = "";
        public string Detalhe { get; init; } = "";
    }

    /// <summary>
    /// Consulta somente leitura de um boleto no banco, para reconciliar títulos que ficaram sem saber se o
    /// registro chegou lá. Diferente do ConsultarStatus, distingue "não existe" de "erro": falha de HTTP ou
    /// resposta ilegível lança exceção, nunca vira NaoEncontrado — um "não existe" errado levaria a reemitir
    /// um boleto que está aberto no banco.
    /// </summary>
    public interface IConsultaRegistroOnline
    {
        Task<ConsultaRegistro> ConsultarRegistro(Boleto boleto);
    }

    /// <summary>Pagamento de uma cobrança Pix (o Pix pago do QR de um bolecode), da consulta da cobv.</summary>
    public sealed class PagamentoPix
    {
        public decimal Valor { get; init; }
        /// <summary>Momento do pagamento (horario da API Pix, com fuso).</summary>
        public DateTimeOffset Horario { get; init; }
        public string EndToEndId { get; init; } = "";
    }

    /// <summary>
    /// Consulta da cobrança Pix com vencimento (GET cobv/{txid}, padrão do Bacen) do QR de um bolecode, para
    /// liquidar o título que o banco diz pago pelo Pix sem trazer o pagamento na consulta do boleto (#1gaepaw23t1).
    /// null = a cobv não tem Pix pago; falha de HTTP ou resposta ilegível lança exceção.
    /// </summary>
    public interface IConsultaPagamentoPix
    {
        Task<PagamentoPix?> ConsultarPagamentoPix(string txid);
    }

    /// <summary>Leitura das respostas das consultas (separada da chamada HTTP para poder testar).</summary>
    public static class ConsultaRegistroLeitura
    {
        /// <summary>
        /// GET boletoscash/v2/boletos?nosso_numero=... do Itaú (o nosso número é nosso no Itaú):
        /// data[] vazio = não existe; situacao_geral_boleto "Em Aberto" / "Paga" / "Baixada" (ver <see cref="SituacaoItau"/>).
        /// </summary>
        public static ConsultaRegistro Itau(string json)
        {
            JObject ret = JObject.Parse(json);
            if (ret["data"] is not JArray data)
                throw new FormatException("resposta do Itaú sem a lista data");
            if (data.Count == 0)
                return new ConsultaRegistro { Situacao = SituacaoRegistro.NaoEncontrado };

            var individual = data[0].SelectToken("dado_boleto.dados_individuais_boleto[0]");
            string situacao = (string?)individual?["situacao_geral_boleto"] ?? "";
            string motivo = MotivoBaixaItau(data[0]);
            return new ConsultaRegistro
            {
                Situacao = SituacaoItau(data[0]),
                Encontrados = data.Count,
                NossoNumeroBanco = (string?)individual?["numero_nosso_numero"] ?? "",
                Detalhe = motivo == "" ? situacao : $"{situacao} ({motivo})",
            };
        }

        /// <summary>
        /// Resposta do GET cobv/{txid} (formato do Bacen, #1gaepaw23t1): o primeiro item de pix[] com valor &gt; 0
        /// e horario legível; null sem ele. status, devolucoes e valor.original são ignorados. Resposta sem JSON
        /// lança.
        /// </summary>
        public static PagamentoPix? PixCobv(string json)
        {
            // horario fica texto, para ler o fuso como veio
            JObject ret = JsonConvert.DeserializeObject<JObject>(json, new JsonSerializerSettings { DateParseHandling = DateParseHandling.None })
                ?? throw new FormatException("resposta da cobv vazia");
            if (ret["pix"] is not JArray pix)
                return null;
            foreach (JToken item in pix)
            {
                string valor = item["valor"]?.ToString() ?? "";
                string horario = item["horario"]?.ToString() ?? "";
                if (!decimal.TryParse(valor, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal v) || v <= 0)
                    continue;
                if (!DateTimeOffset.TryParse(horario, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTimeOffset h))
                    continue;
                return new PagamentoPix { Valor = v, Horario = h, EndToEndId = item["endToEndId"]?.ToString() ?? "" };
            }
            return null;
        }

        /// <summary>
        /// Situação de um boleto ($.data[i]) da consulta do Itaú (#1gaepaw23t1).
        ///
        /// "Baixada" não quer dizer baixa: o bolecode pago pelo Pix do QR sai do Itaú como "baixa por ter sido
        /// liquidado" (o dinheiro entra como Pix, sem valor no boleto), e ler isso como baixa levava o título a
        /// Baixado, que a francesinha não liquida mais (a linha BL do dia era consumida sem baixar a conta).
        /// Por isso "Baixada" só é <see cref="SituacaoRegistro.Baixado"/> quando o banco dá um motivo que não é
        /// liquidação; com pagamento ou motivo de liquidação é <see cref="SituacaoRegistro.Pago"/>; sem nada
        /// que distinga, <see cref="SituacaoRegistro.Desconhecida"/>. Mesma regra do service_financial (Go).
        ///
        /// Os nomes vêm da documentação do boletoscash v2 e do fórum do ACBr (baixa.motivo_baixa = "BAIXA POR
        /// TER SIDO LIQUIDADO"), não de uma resposta vista em produção: a leitura é tolerante de propósito.
        /// </summary>
        public static SituacaoRegistro SituacaoItau(JToken boleto)
        {
            string situacao = (string?)boleto.SelectToken("dado_boleto.dados_individuais_boleto[0].situacao_geral_boleto") ?? "";
            switch (situacao)
            {
                case "Em Aberto":
                    return SituacaoRegistro.Aberto;
                case "Paga":
                    return SituacaoRegistro.Pago;
                case "Baixada":
                    break;
                default:
                    return SituacaoRegistro.Desconhecida;
            }

            if (TemPagamentoItau(boleto))
                return SituacaoRegistro.Pago;
            bool temMotivo = false;
            foreach (JToken baixa in boleto.SelectTokens("$..baixa"))
            {
                foreach (JValue valor in Valores(baixa))
                {
                    if (valor.Type == JTokenType.String && SemAcento((string?)valor ?? "").Contains("LIQUID"))
                        return SituacaoRegistro.Pago;
                    if (valor.Parent is JProperty p && p.Name.Contains("motivo", StringComparison.OrdinalIgnoreCase)
                        && !string.IsNullOrWhiteSpace(valor.ToString()))
                        temMotivo = true;
                }
            }
            return temMotivo ? SituacaoRegistro.Baixado : SituacaoRegistro.Desconhecida;
        }

        /// <summary>Algum pagamento com valor em dado_boleto.pagamentos_cobranca.</summary>
        private static bool TemPagamentoItau(JToken boleto)
        {
            foreach (JToken pagamento in boleto.SelectTokens("$..pagamentos_cobranca[*]"))
            {
                JToken? v = pagamento["valor_pago_total_cobranca"];
                if (v != null && v.Type != JTokenType.Null
                    && decimal.TryParse(v.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out decimal d) && d > 0)
                    return true;
            }
            return false;
        }

        /// <summary>Os textos do bloco de baixa (motivo), para o detalhe da reconciliação; vazio sem eles.</summary>
        private static string MotivoBaixaItau(JToken boleto)
        {
            var textos = boleto.SelectTokens("$..baixa")
                .SelectMany(Valores)
                .Where(v => v.Parent is JProperty p && p.Name.Contains("motivo", StringComparison.OrdinalIgnoreCase))
                .Select(v => v.ToString().Trim())
                .Where(s => s != "")
                .Distinct();
            return string.Join("; ", textos);
        }

        private static IEnumerable<JValue> Valores(JToken t) =>
            t is JContainer c ? c.DescendantsAndSelf().OfType<JValue>() : t is JValue v ? new[] { v } : Enumerable.Empty<JValue>();

        private static string SemAcento(string s)
        {
            string decomposto = s.Normalize(System.Text.NormalizationForm.FormD);
            var sb = new System.Text.StringBuilder(decomposto.Length);
            foreach (char c in decomposto)
                if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                    sb.Append(c);
            return sb.ToString().ToUpperInvariant();
        }

        /// <summary>
        /// GET pagadores/{cpfCnpj}/boletos do Sicoob V3: {"resultado": [...]} com os boletos do pagador; casa pelo
        /// seuNumero ou identificacaoBoletoEmpresa, que o registro manda com o id do título. Nenhum item casando
        /// = não existe; mais de um = duplicata no banco (todos vão no Detalhe).
        /// </summary>
        public static ConsultaRegistro SicoobV3PorPagador(string json, string seuNumero)
        {
            JObject ret = JObject.Parse(json);
            // sem a chave é resposta em outro formato (erro com 200, por exemplo): não dá para dizer "não existe"
            JToken resultado = ret["resultado"] ?? throw new FormatException("resposta do Sicoob sem a chave resultado");
            if (resultado.Type == JTokenType.Null)
                return new ConsultaRegistro { Situacao = SituacaoRegistro.NaoEncontrado };
            if (resultado is not JArray itens)
                throw new FormatException("resposta do Sicoob sem a lista resultado");

            var casados = itens
                .Where(i => (string?)i["seuNumero"] == seuNumero || (string?)i["identificacaoBoletoEmpresa"] == seuNumero)
                .ToList();
            if (casados.Count == 0)
                return new ConsultaRegistro { Situacao = SituacaoRegistro.NaoEncontrado };

            var situacoes = casados.Select(i => (string?)i["situacaoBoleto"] ?? "").ToList();
            var nossos = casados.Select(i => i["nossoNumero"]?.ToString() ?? "").ToList();
            // com duplicata, a situação que importa é a de algum aberto ou pago
            SituacaoRegistro situacao = situacoes.Select(SituacaoSicoob)
                .OrderBy(s => s switch { SituacaoRegistro.Pago => 0, SituacaoRegistro.Aberto => 1, SituacaoRegistro.Desconhecida => 2, _ => 3 })
                .First();
            return new ConsultaRegistro
            {
                Situacao = situacao,
                Encontrados = casados.Count,
                NossoNumeroBanco = string.Join(" ", nossos),
                Detalhe = string.Join(" | ", situacoes),
            };
        }

        /// <summary>"Em Aberto", "Liquidado", "Baixado" (os mesmos do GET boletos); o resto fica Desconhecida.</summary>
        public static SituacaoRegistro SituacaoSicoob(string situacao)
        {
            string s = (situacao ?? "").Trim().ToLowerInvariant();
            if (s.Contains("aberto")) return SituacaoRegistro.Aberto;
            if (s.Contains("liquidado")) return SituacaoRegistro.Pago;
            if (s.Contains("baixado")) return SituacaoRegistro.Baixado;
            return SituacaoRegistro.Desconhecida;
        }
    }
}
