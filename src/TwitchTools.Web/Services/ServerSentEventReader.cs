using System.Runtime.CompilerServices;
using System.Text;

namespace TwitchTools.Web.Services;

public static class ServerSentEventReader
{
    /// <summary>
    /// Yields the data of each event in a text/event-stream; ends when the stream ends or sends
    /// nothing (not even a comment) for <paramref name="idleTimeout"/>.
    /// </summary>
    public static async IAsyncEnumerable<string> ReadAsync(
        TextReader reader,
        TimeSpan idleTimeout,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var data = new StringBuilder();
        while (true)
        {
            string? line;
            using (var idle = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                idle.CancelAfter(idleTimeout);
                try
                {
                    line = await reader.ReadLineAsync(idle.Token);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    yield break;
                }
            }

            if (line is null)
            {
                if (data.Length > 0)
                {
                    yield return data.ToString();
                }

                yield break;
            }

            if (line.Length == 0)
            {
                if (data.Length > 0)
                {
                    yield return data.ToString();
                    data.Clear();
                }

                continue;
            }

            if (line.StartsWith("data:", StringComparison.Ordinal))
            {
                if (data.Length > 0)
                {
                    data.Append('\n');
                }

                data.Append(line.AsSpan(5).TrimStart(' '));
            }

            // Comments (":"), event:, id: and retry: lines carry nothing this app uses.
        }
    }
}
