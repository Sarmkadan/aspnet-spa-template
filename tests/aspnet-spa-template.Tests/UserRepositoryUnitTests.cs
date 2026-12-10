#nullable enable
using AspNetSpaTemplate.Data;
using AspNetSpaTemplate.Data.Repositories;
using FluentAssertions;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using System.Data;
using System.Data.Common;
using Xunit;

namespace AspNetSpaTemplate.Tests;

/// <summary>
/// Verifies that <see cref="UserRepository"/> queries translate to SQL Server SQL without a live database.
/// The SQL Server provider is given a connection that reports itself as open; its commands record the
/// generated SQL and parameters and then abort, so no server is ever contacted.
/// </summary>
public sealed class UserRepositoryUnitTests
{
    [Fact]
    public async Task GetByEmailAsync_MixedCaseEmail_TranslatesWithoutLowerAndSoftDeleteFilter()
    {
        var captured = await CaptureAsync(repo => repo.GetByEmailAsync("User@Example.com"));

        captured.Sql.Should().Contain("[DeletedAt] IS NULL").And.NotContain("LOWER(");
        captured.Parameters.Should().Contain("user@example.com");
    }

    [Fact]
    public async Task EmailExistsAsync_MixedCaseEmail_TranslatesWithoutLowerAndSoftDeleteFilter()
    {
        var captured = await CaptureAsync(repo => repo.EmailExistsAsync("User@Example.com"));

        captured.Sql.Should().Contain("[DeletedAt] IS NULL").And.NotContain("LOWER(");
        captured.Parameters.Should().Contain("user@example.com");
    }

    [Fact]
    public async Task GetActiveUsersAsync_Query_TranslatesWithSoftDeleteFilter()
    {
        var captured = await CaptureAsync(repo => repo.GetActiveUsersAsync());

        captured.Sql.Should().Contain("[DeletedAt] IS NULL");
    }

    [Fact]
    public async Task GetVerifiedUsersAsync_Query_TranslatesWithSoftDeleteFilter()
    {
        var captured = await CaptureAsync(repo => repo.GetVerifiedUsersAsync());

        captured.Sql.Should().Contain("[DeletedAt] IS NULL");
    }

    [Fact]
    public async Task GetRecentlyActiveAsync_Query_TranslatesWithSoftDeleteFilter()
    {
        var captured = await CaptureAsync(repo => repo.GetRecentlyActiveAsync());

        captured.Sql.Should().Contain("[DeletedAt] IS NULL");
    }

    [Fact]
    public async Task GetUsersByCountryAsync_Query_TranslatesWithSoftDeleteFilter()
    {
        var captured = await CaptureAsync(repo => repo.GetUsersByCountryAsync("PL"));

        captured.Sql.Should().Contain("[DeletedAt] IS NULL");
    }

    [Fact]
    public async Task GetUserCountAsync_Query_TranslatesWithSoftDeleteFilter()
    {
        var captured = await CaptureAsync(repo => repo.GetUserCountAsync());

        captured.Sql.Should().Contain("[DeletedAt] IS NULL");
    }

    [Fact]
    public async Task GetActiveUserCountAsync_Query_TranslatesWithSoftDeleteFilter()
    {
        var captured = await CaptureAsync(repo => repo.GetActiveUserCountAsync());

        captured.Sql.Should().Contain("[DeletedAt] IS NULL");
    }

    [Fact]
    public async Task GetByIdAsync_Query_TranslatesWithSoftDeleteFilter()
    {
        var captured = await CaptureAsync(repo => repo.GetByIdAsync(1));

        captured.Sql.Should().Contain("[DeletedAt] IS NULL");
    }

    [Fact]
    public async Task GetAllAsync_Query_TranslatesWithSoftDeleteFilter()
    {
        var captured = await CaptureAsync(repo => repo.GetAllAsync());

        captured.Sql.Should().Contain("[DeletedAt] IS NULL");
    }

    private static async Task<CapturedCommand> CaptureAsync(Func<UserRepository, Task> query)
    {
        CapturedCommand? captured = null;
        var connection = new CaptureConnection(command => captured = command);
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlServer(connection)
            .Options;

        await using var context = new AppDbContext(options);
        var repository = new UserRepository(context);

        var exception = await Record.ExceptionAsync(() => query(repository));

        exception.Should().BeOfType<CommandCapturedException>(
            "the query should translate to SQL and reach command execution without a translation error");
        return captured ?? throw new InvalidOperationException("No SQL command was captured.");
    }

    private sealed record CapturedCommand(string Sql, IReadOnlyList<object?> Parameters);

    private sealed class CommandCapturedException : Exception
    {
    }

    /// <summary>Connection that reports itself as open and never talks to a server.</summary>
    private sealed class CaptureConnection(Action<CapturedCommand> onCapture) : DbConnection
    {
        [System.Diagnostics.CodeAnalysis.AllowNull]
        public override string ConnectionString { get; set; } = "Server=unused;Database=unused";
        public override string Database => "unused";
        public override string DataSource => "unused";
        public override string ServerVersion => "16.0.0";
        public override ConnectionState State => ConnectionState.Open;

        public override void ChangeDatabase(string databaseName) { }
        public override void Close() { }
        public override void Open() { }
        protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) => throw new NotSupportedException();
        protected override DbCommand CreateDbCommand() => new CaptureCommand(onCapture);
    }

    /// <summary>Command that delegates configuration to a real <see cref="SqlCommand"/> and records execution.</summary>
    private sealed class CaptureCommand(Action<CapturedCommand> onCapture) : DbCommand
    {
        private readonly SqlCommand _inner = new();

        [System.Diagnostics.CodeAnalysis.AllowNull]
        public override string CommandText { get => _inner.CommandText; set => _inner.CommandText = value; }
        public override int CommandTimeout { get => _inner.CommandTimeout; set => _inner.CommandTimeout = value; }
        public override CommandType CommandType { get => _inner.CommandType; set => _inner.CommandType = value; }
        public override bool DesignTimeVisible { get => _inner.DesignTimeVisible; set => _inner.DesignTimeVisible = value; }
        public override UpdateRowSource UpdatedRowSource { get => _inner.UpdatedRowSource; set => _inner.UpdatedRowSource = value; }
        protected override DbConnection? DbConnection { get; set; }
        protected override DbTransaction? DbTransaction { get; set; }
        protected override DbParameterCollection DbParameterCollection => _inner.Parameters;

        public override void Cancel() => _inner.Cancel();
        public override int ExecuteNonQuery() => throw Capture();
        public override object? ExecuteScalar() => throw Capture();
        public override void Prepare() => _inner.Prepare();
        protected override DbParameter CreateDbParameter() => _inner.CreateParameter();
        protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior) => throw Capture();

        private CommandCapturedException Capture()
        {
            var parameters = _inner.Parameters.Cast<DbParameter>().Select(p => p.Value).ToList();
            onCapture(new CapturedCommand(_inner.CommandText, parameters));
            return new CommandCapturedException();
        }
    }
}
