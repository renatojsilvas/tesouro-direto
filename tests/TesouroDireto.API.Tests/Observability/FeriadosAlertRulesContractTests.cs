using System.Reflection;
using Prometheus;
using TesouroDireto.Infrastructure.Observability;
using YamlDotNet.RepresentationModel;

namespace TesouroDireto.API.Tests.Observability;

/// <summary>
/// Trava as regras de feriados de `infra/grafana/cloud/rules.yaml`. Os nomes de métrica e de
/// label vêm dos coletores que o `BusinessMetrics` registra, nunca de literal repetido aqui, e
/// cada asserção é feita dentro do nó YAML do próprio uid.
/// </summary>
public class FeriadosAlertRulesContractTests
{
    [Fact]
    public void RegraDeFalhaDeImport_ConsultaOCounterRegistradoNoOutcomeDeFalha()
    {
        var counter = ColetorRegistrado<Counter>("feriados_import");
        var label = Assert.Single(counter.LabelNames);

        AssertRegra(
            "td-feriados-import-falha",
            $"increase({counter.Name}{{job=\"tesouro-direto-api\",{label}=\"failure\"}}[24h])",
            comparador: "gt",
            limiar: "0",
            duracao: "5m");
    }

    [Fact]
    public void RegraDeAnoLimite_ConsultaOGaugeRegistradoContraOAnoCorrente()
    {
        var gauge = ColetorRegistrado<Gauge>("feriados_");

        AssertRegra(
            "td-feriados-ano-limite",
            $"max({gauge.Name}{{job=\"tesouro-direto-api\"}}) - scalar(year())",
            comparador: "lt",
            limiar: "2",
            duracao: "1h");
    }

    [Fact]
    public void RegraDeAnoLimite_ResumoCobreTabelaSemNenhumFeriado()
    {
        var resumo = Texto(Mapa(Regra("td-feriados-ano-limite"), "annotations"), "summary");

        Assert.Contains("nenhum feriado cadastrado", resumo, StringComparison.OrdinalIgnoreCase);
    }

    private static T ColetorRegistrado<T>(string prefixo) where T : Collector =>
        Assert.Single(
            typeof(BusinessMetrics)
                .GetFields(BindingFlags.NonPublic | BindingFlags.Static)
                .Select(campo => campo.GetValue(null))
                .OfType<T>(),
            coletor => coletor.Name.StartsWith(prefixo, StringComparison.Ordinal));

    private static void AssertRegra(string uid, string expr, string comparador, string limiar, string duracao)
    {
        var regra = Regra(uid);

        Assert.Equal("1m", Texto(Grupo(), "interval"));
        Assert.Equal("C", Texto(regra, "condition"));
        Assert.Equal("OK", Texto(regra, "noDataState"));
        Assert.Equal("Alerting", Texto(regra, "execErrState"));
        Assert.Equal("false", Texto(regra, "isPaused"));
        Assert.Equal(duracao, Texto(regra, "for"));
        Assert.Equal("warning", Texto(Mapa(regra, "labels"), "severity"));

        var consulta = No(regra, "A");
        Assert.Equal("__DS_PROM__", Texto(consulta, "datasourceUid"));
        var janela = Mapa(consulta, "relativeTimeRange");
        Assert.Equal("600", Texto(janela, "from"));
        Assert.Equal("0", Texto(janela, "to"));
        Assert.Equal("true", Texto(Mapa(consulta, "model"), "instant"));
        Assert.Equal(expr, Texto(Mapa(consulta, "model"), "expr"));

        var limite = No(regra, "C");
        Assert.Equal("__expr__", Texto(limite, "datasourceUid"));
        var modelo = Mapa(limite, "model");
        Assert.Equal("A", Texto(modelo, "expression"));
        Assert.Equal("threshold", Texto(modelo, "type"));

        var condicao = (YamlMappingNode)Assert.Single(Lista(modelo, "conditions"));
        var avaliador = Mapa(condicao, "evaluator");
        Assert.Equal(comparador, Texto(avaliador, "type"));
        Assert.Equal(limiar, ((YamlScalarNode)Assert.Single(Lista(avaliador, "params"))).Value);
    }

    private static YamlMappingNode Grupo()
    {
        var yaml = new YamlStream();
        using var reader = new StreamReader(Path.Combine(RepoRoot(), "infra/grafana/cloud/rules.yaml"));
        yaml.Load(reader);

        return Assert.Single(
            Lista((YamlMappingNode)yaml.Documents[0].RootNode, "groups").Cast<YamlMappingNode>(),
            grupo => Texto(grupo, "name") == "tesouro-alertas");
    }

    private static YamlMappingNode Regra(string uid) =>
        Assert.Single(Lista(Grupo(), "rules").Cast<YamlMappingNode>(), regra => Texto(regra, "uid") == uid);

    private static YamlMappingNode No(YamlMappingNode regra, string refId) =>
        Assert.Single(Lista(regra, "data").Cast<YamlMappingNode>(), no => Texto(no, "refId") == refId);

    private static YamlNode Filho(YamlMappingNode no, string chave) => no.Children[new YamlScalarNode(chave)];

    private static YamlMappingNode Mapa(YamlMappingNode no, string chave) => (YamlMappingNode)Filho(no, chave);

    private static IEnumerable<YamlNode> Lista(YamlMappingNode no, string chave) =>
        ((YamlSequenceNode)Filho(no, chave)).Children;

    private static string Texto(YamlMappingNode no, string chave) => ((YamlScalarNode)Filho(no, chave)).Value!;

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "docker-compose.yml")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repo root não encontrado");
    }
}
