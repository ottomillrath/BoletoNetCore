using System;
using System.Collections.Generic;
using BoletoNetCore.Exceptions;
using BoletoNetCore.Extensions;
using Microsoft.VisualBasic;

namespace BoletoNetCore
{
    public static class Banco
    {
        /// <summary>
        /// Uma instância nova por chamada. O banco guarda o beneficiário, as credenciais da API, o token e
        /// clientes HTTP com o certificado da conta: uma instância compartilhada pelo processo (como era)
        /// misturava contas de empresas diferentes que usam o mesmo banco ao mesmo tempo.
        /// </summary>
        private static readonly Dictionary<int, Func<IBanco>> Bancos = new Dictionary<int, Func<IBanco>>
        {
            [001] = () => new BancoBrasil(),
            [004] = () => new BancoNordeste(),
            [033] = () => new BancoSantander(),
            [041] = () => new BancoBanrisul(),
            [077] = () => new BancoInter(),
            [084] = () => new BancoUniprimeNortePR(),
            [085] = () => new BancoCecred(),
            [104] = () => new BancoCaixa(),
            [133] = () => new BancoCresol(),
            [198] = () => new BancoPagarMe(),
            [237] = () => new BancoBradesco(),
            [341] = () => new BancoItau(),
            [422] = () => new BancoSafra(),
            [462] = () => new BancoStarkBank(),
            [748] = () => new BancoSicredi(),
            [756] = () => new BancoSicoob()
        };

        public static IBanco Instancia(int codigoBanco)
            => (Bancos.TryGetValue(codigoBanco, out var criar) ? criar : throw BoletoNetCoreException.BancoNaoImplementado(codigoBanco))();

        public static IBanco Instancia(Bancos codigoBanco)
            => Instancia((int)codigoBanco);

        /// <summary>
        ///     Formata código de barras
        ///     O código de barra para cobrança contém 44 posições dispostas da seguinte forma:
        ///     01 a 03 - 3 - Identificação  do  Banco
        ///     04 a 04 - 1 - Código da Moeda
        ///     05 a 05 - 1 - Dígito verificador do Código de Barras
        ///     06 a 09 - 4 - Fator de vencimento
        ///     10 a 19 - 10 - Valor
        ///     20 a 44 - 25 - Campo Livre
        /// </summary>
        public static void FormataCodigoBarra(Boleto boleto)
        {
            var banco = boleto.Banco;
            var codigoBarra = boleto.CodigoBarra;
            codigoBarra.CampoLivre = banco.FormataCodigoBarraCampoLivre(boleto);

            if (codigoBarra.CampoLivre.Length != 25)
                throw new Exception($"Campo Livre ({codigoBarra.CampoLivre}) deve conter 25 dígitos.");

            // Formata Código de Barras do Boleto
            codigoBarra.CodigoBanco = banco.Codigo.ToString().FitStringLength(3, '0');
            codigoBarra.Moeda = boleto.CodigoMoeda;
            codigoBarra.FatorVencimento = boleto.DataVencimento.FatorVencimento();
            codigoBarra.ValorDocumento = boleto.ValorTitulo.ToString("N2").Replace(",", "").Replace(".", "").PadLeft(10, '0');
        }

        /// <summary>
        /// Formata Mensagens de Juros e Multa e Desconto nas instruções do Caixa
        /// </summary>
        /// <param name="boleto"></param>
        public static void FormataMensagemInstrucao(Boleto boleto)
        {
            boleto.MensagemInstrucoesCaixaFormatado = "";

            //JUROS
            if (boleto.ImprimirValoresAuxiliares == true && boleto.ValorJurosDia > 0)
            {
                boleto.MensagemInstrucoesCaixaFormatado += $"Cobrar juros de R$ {boleto.ValorJurosDia.ToString("N2")} por dia de atraso APÓS {boleto.DataJuros.ToString("dd/MM/yyyy")}{StringExtensions.NewLineCRLF}";
            }
            else if (boleto.ImprimirValoresAuxiliares == true && boleto.PercentualJurosDia > 0)
            {
                if (boleto.Banco.Codigo == 85)
                {// evolua ou desevolua 
                    var perc = Math.Round(boleto.PercentualJurosDia * 30, 2);
                    boleto.MensagemInstrucoesCaixaFormatado += $"Cobrar juros de {perc.ToString("N2")}% ao mês{StringExtensions.NewLineCRLF}";
                }
                else
                {
                    boleto.MensagemInstrucoesCaixaFormatado += $"Cobrar juros de {boleto.PercentualJurosDia.ToString("N2")}% por dia de atraso APÓS {boleto.DataJuros.ToString("dd/MM/yyyy")}{StringExtensions.NewLineCRLF}";
                }
            }

            //MULTA
            if (boleto.ImprimirValoresAuxiliares == true && boleto.ValorMulta > 0)
            {
                boleto.MensagemInstrucoesCaixaFormatado += $"Cobrar multa de R$ {boleto.ValorMulta.ToString("N2")} a partir DE {boleto.DataMulta.ToString("dd/MM/yyyy")}{StringExtensions.NewLineCRLF}";
            }
            else if (boleto.ImprimirValoresAuxiliares == true && boleto.PercentualMulta > 0)
            {
                boleto.MensagemInstrucoesCaixaFormatado += $"Cobrar multa de {boleto.PercentualMulta.ToString("N2")}% a partir DE {boleto.DataMulta.ToString("dd/MM/yyyy")}{StringExtensions.NewLineCRLF}";
            }

            //DESCONTO
            if (boleto.ImprimirValoresAuxiliares == true && boleto.ValorDesconto > 0)
            {
                boleto.MensagemInstrucoesCaixaFormatado += $"Conceder desconto de R$ {boleto.ValorDesconto.ToString("N2")} ATÉ {boleto.DataDesconto.ToString("dd/MM/yyyy")}{StringExtensions.NewLineCRLF}";
            }

            //Aqui, define se a mensagem de instrução manual deve ser impressa, 
            //na minha visão se o usuário passou uma instrução, esta deveria ser impressa sempre.
            //Entretanto, para manter o comportamento atual sem quebrar nenhuma aplicação, foi criado um parâmetro com valor "false"
            //https://github.com/BoletoNet/BoletoNetCore/pull/91
            if (boleto.ImprimirMensagemInstrucao && boleto.MensagemInstrucoesCaixa?.Length > 0)
            {
                boleto.MensagemInstrucoesCaixaFormatado += StringExtensions.NewLineCRLF;
                boleto.MensagemInstrucoesCaixaFormatado += boleto.MensagemInstrucoesCaixa;
            }

        }

        /// <summary>
        ///     A linha digitável será composta por cinco campos:
        ///     1º campo
        ///     composto pelo código de Banco, código da moeda, as cinco primeiras posições do campo
        ///     livre e o dígito verificador deste campo;
        ///     2° campo
        ///     composto pelas posições 6ª a 15ª do campo livre e o dígito verificador deste campo;
        ///     3º campo
        ///     composto pelas posições 16ª a 25ª do campo livre e o dígito verificador deste campo;
        ///     4º campo
        ///     composto pelo dígito verificador do código de barras, ou seja, a 5ª posição do código de
        ///     barras;
        ///     5º campo
        ///     Composto pelo fator de vencimento com 4(quatro) caracteres e o valor do documento com 10(dez) caracteres, sem
        ///     separadores e sem edição.
        /// </summary>
        public static void FormataLinhaDigitavel(Boleto boleto)
        {
            var codigoBarra = boleto.CodigoBarra;
            if (string.IsNullOrWhiteSpace(codigoBarra.CampoLivre))
            {
                codigoBarra.LinhaDigitavel = "";
                return;
            }
            //BBBMC.CCCCD1 CCCCC.CCCCCD2 CCCCC.CCCCCD3 D4 FFFFVVVVVVVVVV

            var codigoDeBarras = codigoBarra.CodigoDeBarras;

            #region Campo 1

            // POSIÇÃO 1 A 3 DO CODIGO DE BARRAS
            var bbb = codigoDeBarras.Substring(0, 3);
            // POSIÇÃO 4 DO CODIGO DE BARRAS
            var m = codigoDeBarras.Substring(3, 1);
            // POSIÇÃO 20 A 24 DO CODIGO DE BARRAS
            var ccccc = codigoDeBarras.Substring(19, 5);
            // Calculo do Dígito
            var d1 = CalcularDvModulo10(bbb + m + ccccc);
            // Formata Grupo 1
            var grupo1 = $"{bbb}{m}{ccccc.Substring(0, 1)}.{ccccc.Substring(1, 4)}{d1} ";

            #endregion Campo 1

            #region Campo 2

            //POSIÇÃO 25 A 34 DO COD DE BARRAS
            var d2A = codigoDeBarras.Substring(24, 10);
            // Calculo do Dígito
            var d2B = CalcularDvModulo10(d2A).ToString();
            // Formata Grupo 2
            var grupo2 = $"{d2A.Substring(0, 5)}.{d2A.Substring(5, 5)}{d2B} ";

            #endregion Campo 2

            #region Campo 3

            //POSIÇÃO 35 A 44 DO CODIGO DE BARRAS
            var d3A = codigoDeBarras.Substring(34, 10);
            // Calculo do Dígito
            var d3B = CalcularDvModulo10(d3A).ToString();
            // Formata Grupo 3
            var grupo3 = $"{d3A.Substring(0, 5)}.{d3A.Substring(5, 5)}{d3B} ";

            #endregion Campo 3

            #region Campo 4

            // Dígito Verificador do Código de Barras
            var grupo4 = $"{codigoBarra.DigitoVerificador} ";

            #endregion Campo 4

            #region Campo 5

            //POSICAO 6 A 9 DO CODIGO DE BARRAS
            var d5A = codigoDeBarras.Substring(5, 4);
            //POSICAO 10 A 19 DO CODIGO DE BARRAS
            var d5B = codigoDeBarras.Substring(9, 10);
            // Formata Grupo 5
            var grupo5 = $"{d5A}{d5B}";

            #endregion Campo 5

            codigoBarra.LinhaDigitavel = $"{grupo1}{grupo2}{grupo3}{grupo4}{grupo5}";
        }

        private static int CalcularDvModulo10(string texto)
        {
            int soma = 0, peso = 2;
            for (var i = texto.Length; i > 0; i--)
            {
                var resto = Convert.ToInt32(texto.MidVB(i, 1)) * peso;
                if (resto > 9)
                    resto = resto / 10 + resto % 10;
                soma += resto;
                if (peso == 2)
                    peso = 1;
                else
                    peso = peso + 1;
            }
            var digito = (10 - soma % 10) % 10;
            return digito;
        }
    }
}