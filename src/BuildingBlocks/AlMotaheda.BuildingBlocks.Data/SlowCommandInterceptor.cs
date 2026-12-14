using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace AlMotaheda.BuildingBlocks.Data;

/// <summary>
/// Logs a warning for every SQL command slower than <c>Database:SlowCommandMs</c> (default 500 ms): how long it took and
/// its text. EF Core sends values as parameters (<c>@p0</c>, <c>@__id_0</c>), so the text never holds a name, an amount
/// or a token; the values themselves are never logged. Fast commands cost one comparison.
/// </summary>
public sealed partial class SlowCommandInterceptor(ILogger<SlowCommandInterceptor> logger, IConfiguration configuration) : DbCommandInterceptor
{
    public const string Setting = "Database:SlowCommandMs";
    private const int TextLimit = 2_000;
    private readonly TimeSpan _threshold = TimeSpan.FromMilliseconds(configuration.GetValue(Setting, 500));

    public override DbDataReader ReaderExecuted(DbCommand command, CommandExecutedEventData eventData, DbDataReader result)
    {
        Check(command, eventData);
        return result;
    }

    public override ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command, CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default)
    {
        Check(command, eventData);
        return ValueTask.FromResult(result);
    }

    public override int NonQueryExecuted(DbCommand command, CommandExecutedEventData eventData, int result)
    {
        Check(command, eventData);
        return result;
    }

    public override ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        Check(command, eventData);
        return ValueTask.FromResult(result);
    }

    public override object? ScalarExecuted(DbCommand command, CommandExecutedEventData eventData, object? result)
    {
        Check(command, eventData);
        return result;
    }

    public override ValueTask<object?> ScalarExecutedAsync(DbCommand command, CommandExecutedEventData eventData, object? result, CancellationToken cancellationToken = default)
    {
        Check(command, eventData);
        return ValueTask.FromResult(result);
    }

    private void Check(DbCommand command, CommandExecutedEventData eventData)
    {
        if (eventData.Duration < _threshold)
        {
            return;
        }

        var text = command.CommandText.Length > TextLimit ? command.CommandText[..TextLimit] + "…" : command.CommandText;
        SlowCommand(logger, (long)eventData.Duration.TotalMilliseconds, eventData.Context?.GetType().Name, text);
    }

    [LoggerMessage(EventId = 9101, Level = LogLevel.Warning, Message = "Slow SQL command: {ElapsedMs} ms in {Context}: {CommandText}")]
    private static partial void SlowCommand(ILogger logger, long elapsedMs, string? context, string commandText);
}
