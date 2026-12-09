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

    /// <summary>Leitura das respostas das consultas (separada da chamada HTTP para poder testar).</summary>
    public static class ConsultaRegistroLeitura
    {
        /// <summary>
        /// GET boletoscash/v2/boletos?nosso_numero=... do Itaú (o nosso número é nosso no Itaú):
        /// data[] vazio = não existe; situacao_geral_boleto "Em Aberto" / "Paga" / "Baixada".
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
            return new ConsultaRegistro
            {
                Situacao = situacao switch
                {
                    "Em Aberto" => SituacaoRegistro.Aberto,
                    "Paga" => SituacaoRegistro.Pago,
                    "Baixada" => SituacaoRegistro.Baixado,
                    _ => SituacaoRegistro.Desconhecida,
                },
                Encontrados = data.Count,
                NossoNumeroBanco = (string?)individual?["numero_nosso_numero"] ?? "",
                Detalhe = situacao,
            };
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
