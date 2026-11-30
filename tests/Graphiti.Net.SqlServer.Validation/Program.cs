using System.Text;
using Graphiti.JudgeHost;
using Graphiti.JudgeHost.Core;
using Graphiti.SqlServer.Validation;

// The judge host protocol with the SQL Server driver in place of the Neo4j driver.
// It reads one case as a JSON line from standard input and prints one JSON result line, as the judge host does.
// A flow case runs on SQL Server. The result has no "queries" entry, because this driver sends no Cypher.
// The script spikes/sqlserver/validate_flows.py starts this host and compares each result with the golden file.

var stdout = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
Console.SetOut(Console.Error);
using var stdin = new StreamReader(Console.OpenStandardInput(), Encoding.UTF8);

while (await stdin.ReadLineAsync() is { } line)
{
    if (string.IsNullOrWhiteSpace(line))
    {
        continue;
    }

    await stdout.WriteLineAsync(await HostLoop.AnswerAsync(line, Bindings.Pure, Bindings.Registry, SqlFlowRunner.RunAsync));
}

return 0;
