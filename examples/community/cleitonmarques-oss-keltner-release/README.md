# Keltner release — exemplo da comunidade

Autor: CleitonMarques-oss

Estratégia de exemplo baseada nos canais de Keltner, documentada de forma honesta: o backtest reportado terminou em **-0,45%**. Ou seja, nesta configuração ela **perdeu dinheiro** — não é uma recomendação de uso em conta real e não há promessa de lucro.

## Ideia

Os canais de Keltner combinam uma média móvel exponencial (EMA) com bandas baseadas no ATR (Average True Range). A hipótese "release" (liberação) é aguardar um período de compressão, com o preço contido dentro do canal, e só considerar uma entrada quando o preço é liberado dessa compressão e fecha fora da banda, na direção do rompimento.

## Regras propostas

Parâmetros de partida (não otimizados):

- EMA de 20 períodos como linha central;
- ATR de 14 períodos;
- bandas a 1,5 × ATR da linha central.

Entrada:

1. Aguardar o preço permanecer dentro do canal durante a compressão.
2. Considerar compra apenas após fechamento acima da banda superior, e venda apenas após fechamento abaixo da banda inferior.
3. Não perseguir o preço se o candle de liberação já estiver muito distante da banda.

Saída e risco:

- Encerrar a posição se o preço fechar de volta dentro do canal, invalidando a liberação;
- definir stop e tamanho de posição antes da entrada, limitando o risco por operação;
- considerar taxas, spread e slippage em qualquer avaliação — eles podem piorar um resultado que já é negativo.

## Resultado do backtest

| Métrica | Valor |
| --- | --- |
| Retorno reportado | **-0,45%** |

Leitura honesta desse número:

- O resultado é negativo: a estratégia, como testada, não foi lucrativa.
- Um único número de retorno não prova qualidade nem defeito definitivo; sem os artefatos completos de reprodução (ativo, período, timeframe, taxas e configuração exata), ele deve ser tratado apenas como o registro reportado neste exemplo.
- Não ajuste parâmetros apenas para transformar esse resultado em positivo no mesmo período: isso seria overfitting.

## Como avaliar no Bytex

Use o fluxo de backtest/paper do Bytex antes de qualquer uso real, com os mesmos parâmetros documentados acima, e registre ativo, período, timeframe, taxas e slippage junto ao resultado para que outras pessoas consigam reproduzir o teste.

## Limitações e próximos passos

- Este diretório contém, por enquanto, apenas este README de documentação da estratégia.
- Próximos passos naturais: adicionar a configuração executável da estratégia, o comando exato de reprodução e os artefatos do backtest.
- Testar em períodos diferentes (out-of-sample) e em paper trading antes de tirar conclusões.

## Aviso

Conteúdo educacional. Trading envolve risco de perda, inclusive do capital investido. Faça sua própria avaliação e nunca opere com dinheiro que você não pode perder.

## Arquivos executáveis (atualização pedida na revisão)

- `strategy.py` — implementação executável das regras acima (EMA/ATR,
  compressão, entrada no rompimento, saída ao fechar dentro do canal,
  taxas + slippage na entrada e na saída). Só biblioteca padrão.
- `config.json` — configuração exata do backtest (EMA 20, ATR 14,
  bandas 1,5×ATR, compressão mínima de 5 candles, extensão máxima
  1×ATR, fee 10 bps, slippage 5 bps).
- `backtest.py` — runner: `python3 backtest.py` roda com dados
  sintéticos determinísticos (seed 42) só para provar que executa;
  `python3 backtest.py candles.csv` roda nos seus dados OHLC.
- `DATA.md` — instruções de dados: formato CSV exato e como registrar
  ativo/timeframe/período/taxas para o resultado ser reproduzível.
- `ENGINE_RESULT.json` — resultado da execução local determinística
  (500 candles sintéticos, 12 trades). **Dados sintéticos não são
  dados de mercado**: esse número não é performance da estratégia e
  não substitui o resultado reportado de -0,45% nem um backtest no
  Engine com dados reais, que deve ser rodado e anexado com ativo,
  período e timeframe identificados.
