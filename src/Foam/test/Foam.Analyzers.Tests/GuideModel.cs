namespace Foam.Analyzers.Tests;

/// <summary>
/// The application that the guide pages assume. A page that declares one of these types itself replaces it.
/// </summary>
internal static class GuideModel
{
    public const string Usings = """
        global using System;
        global using System.Collections.Generic;
        global using System.Collections.Immutable;
        global using System.Data.Common;
        global using System.Diagnostics;
        global using System.IO;
        global using System.Linq;
        global using System.Net.Http;
        global using System.Threading;
        global using System.Threading.Tasks;
        global using Foam;
        global using Foam.Resilience;
        global using Foam.Testing;
        global using Microsoft.Extensions.DependencyInjection;
        global using Microsoft.Extensions.Hosting;
        global using Microsoft.Extensions.Logging;
        global using Microsoft.Extensions.Time.Testing;
        global using Xunit;
        global using static Foam.Flow;
        global using static Foam.Resilience.Schedule;
        """;

    public const string ProjectTypes = """
        public sealed record Project(int Id, string Name, bool Writable);
        public sealed record ProjectNotFound(int Id);
        public sealed record AccessDenied(int Id);
        public sealed class Writable;

        public sealed class ProjectStore
        {
            private readonly Dictionary<int, Project> _projects = [];

            public Project? Find(int id) => _projects.GetValueOrDefault(id);

            public Project Create(string name)
            {
                var project = new Project(_projects.Keys.DefaultIfEmpty().Max() + 1, name, true);
                Save(project);
                return project;
            }

            public void Save(Project project) => _projects[project.Id] = project;

            public bool Remove(int id) => _projects.Remove(id);
        }
        """;

    public const string Projects = """
        public static partial class Projects
        {
            [Step]
            public readonly partial record struct GetById(int Id)
            {
                private Result<Project> Execute(ProjectStore store)
                    => store.Find(Id) is { } project ? Ok(project) : Error(new ProjectNotFound(Id));
            }
        }

        public static partial class Projects
        {
            [Step]
            public sealed partial record CanWrite([Ensures<Writable>] Project Project)
            {
                private static bool IsWritable([Proves<Writable>] Project project) => project.Writable;

                private IStep<Unit> Execute() => IsWritable(Project) ? Ok() : Error(new AccessDenied(Project.Id));
            }
        }

        public static partial class Projects
        {
            [Step]
            public readonly partial record struct HasWriteAccess([Proves<Writable>(When = true)] Project Project)
            {
                private bool Execute() => Project.Writable;
            }
        }

        public static partial class Projects
        {
            public static partial class Write
            {
                [Step]
                public readonly partial record struct Rename([Requires<Writable>] Project Project, string Name)
                {
                    private Project Execute(ProjectStore store)
                    {
                        var updated = Project with { Name = Name };
                        store.Save(updated);
                        return updated;
                    }
                }
            }
        }

        [Step] public sealed partial record RenameProject(int Id, string Name)
        {
            private IStep<Project> Execute()
                => Projects.GetById(Id).Do(project => Projects.CanWrite(project)).Then(project => Projects.Write.Rename(project, Name));
        }

        public static partial class Projects
        {
            public static partial class Write
            {
                [Step]
                public readonly partial record struct Create(int Id)
                {
                    private Project Execute(ProjectStore store)
                    {
                        var project = new Project(Id, "New", true);
                        store.Save(project);
                        return project;
                    }
                }
            }
        }

        public static partial class Projects
        {
            [Step]
            public readonly partial record struct Copy(Project Project)
            {
                private Project Execute() => Project with { Id = 7 };
            }
        }

        public static partial class Projects
        {
            public static partial class Write
            {
                [Step]
                public readonly partial record struct Archive([Requires<Writable>] Project Project)
                {
                    private Project Execute() => Project;
                }
            }
        }

        public enum Change { Rename, Archive, Keep }

        public static partial class Projects
        {
            [Step]
            public readonly partial record struct CountMembers(int Id)
            {
                private async ValueTask<int> Execute()
                {
                    await Task.Yield();
                    return Id * 3;
                }
            }
        }

        public static partial class Calls
        {
            [Step]
            public readonly partial record struct LogStart(string Text)
            {
                private void Execute() { }
            }
        }

        public sealed record MailServerBusy;

        public static partial class Projects
        {
            [Step]
            public readonly partial record struct NotifyOwner(Project Project)
            {
                private Result<Unit> Execute() => Project.Id > 0 ? Ok() : Error(new MailServerBusy());
            }
        }

        public sealed class ProjectApi(ProjectStore store)
        {
            public async ValueTask<Project?> FindAsync(int id, CancellationToken cancellationToken)
            {
                await Task.Yield();
                cancellationToken.ThrowIfCancellationRequested();
                return store.Find(id);
            }
        }

        public static partial class Projects
        {
            [Step]
            public readonly partial record struct Fetch(int Id)
            {
                private async ValueTask<Result<Project>> Execute(ProjectApi api, CancellationToken cancellationToken)
                    => await api.FindAsync(Id, cancellationToken) is { } project ? Ok(project) : Error(new ProjectNotFound(Id));
            }
        }

        [Step] public sealed partial record FindProject(int Id)
        {
            private IStep<Project> Execute() => Projects.Fetch(Id).Timeout(TimeSpan.FromSeconds(2));
        }

        public sealed class ProjectMailer
        {
            public async Task SendRenamedAsync(Project project, CancellationToken cancellationToken)
                => await Task.Delay(project.Id, cancellationToken);
        }

        public static partial class Projects
        {
            [Step]
            public readonly partial record struct SendRenameMail(Project Project)
            {
                private async ValueTask Execute(ProjectMailer mailer, CancellationToken cancellationToken)
                    => await mailer.SendRenamedAsync(Project, cancellationToken);
            }
        }

        public sealed record Line(string Sku);
        public sealed record OutOfStock(string Sku);

        public static partial class Orders
        {
            public static partial class Write
            {
                [Step]
                public readonly partial record struct Reserve(Line Line)
                {
                    private Result<string> Execute() => Line.Sku == "B" ? Error(new OutOfStock(Line.Sku)) : Ok(Line.Sku);
                }
            }
        }
        """;

    public const string Errors = """
        public sealed record NameTooShort(int Minimum);
        public sealed record InvalidEmail(string Text);
        public sealed record ContactRejected(ImmutableArray<object> Errors);

        public static partial class Projects
        {
            [Step]
            public readonly partial record struct CanUseName(string Name)
            {
                private Result<Unit> Execute() => Name.Length >= 3 ? Ok() : Error(new NameTooShort(3));
            }
        }

        public static partial class Projects
        {
            [Step]
            public readonly partial record struct CanUseEmail(string Email)
            {
                private Result<Unit> Execute() => Email.Contains('@') ? Ok() : Error(new InvalidEmail(Email));
            }
        }

        public static partial class Projects
        {
            public static partial class Write
            {
                [Step]
                public readonly partial record struct Add(string Name, string Owner)
                {
                    private Project Execute(ProjectStore store)
                    {
                        var project = new Project(Owner.Length, Name, true);
                        store.Save(project);
                        return project;
                    }
                }
            }
        }

        [Step] public sealed partial record NewProject(string Name, string Owner)
        {
            private IStep<Project> Execute()
                => Validate(Projects.CanUseName(Name), Projects.CanUseEmail(Owner)).Then((_, _) => Projects.Write.Add(Name, Owner));
        }

        public sealed record RateLimited(bool IsTransient, TimeSpan? RetryAfter);

        public sealed class ImportSource
        {
            public Queue<object> Errors { get; } = [];

            public int Calls { get; set; }
        }

        public static partial class Projects
        {
            public static partial class Write
            {
                [Step]
                public readonly partial record struct Import(int Id)
                {
                    private Result<Project> Execute(ImportSource source)
                    {
                        source.Calls++;
                        return source.Errors.TryDequeue(out var error)
                            ? error switch
                            {
                                RateLimited limited => Error(limited),
                                StoreBusy busy => Error(busy),
                                _ => throw new InvalidOperationException()
                            }
                            : Ok(new Project(Id, "Imported", true));
                    }
                }
            }
        }

        public sealed class DuplicateNameException : Exception;

        public sealed class ProjectDatabase
        {
            public Task<Project> RenameAsync(int id, string name, CancellationToken cancellationToken)
                => name == "Taken" ? throw new DuplicateNameException() : Task.FromResult(new Project(id, name, true));
        }
        """;

    public const string Resources = """
        public sealed record StoreBusy;
        public sealed record CommitFailed;

        public sealed class Lease : IDisposable
        {
            public void Stage(Project project) { }

            public void AddMessage(object message) { }

            public bool Commit() => true;

            public void Dispose() { }
        }

        public sealed class ProjectNotifier
        {
            public Task SendAsync(Project project, CancellationToken cancellationToken) => Task.CompletedTask;
        }

        public sealed class ProjectCache
        {
            public void Remove(int id) { }
        }

        public sealed class LeaseStore
        {
            public int BusyTries { get; set; }

            public int Tries { get; private set; }

            public Lease? TryOpen() => ++Tries <= BusyTries ? null : new Lease();
        }

        public static partial class Transactions
        {
            [Step]
            public readonly partial record struct Begin
            {
                private Result<Lease> Execute(LeaseStore store)
                    => store.TryOpen() is { } lease ? Ok(lease) : Error(new StoreBusy());
            }
        }

        public static partial class Transactions
        {
            [Step]
            public readonly partial record struct Commit(Lease Lease)
            {
                private Result<Unit> Execute() => Lease.Commit() ? Ok() : Error(new CommitFailed());
            }
        }

        public static partial class Projects
        {
            public static partial class Write
            {
                [Step]
                public readonly partial record struct StageName([Requires<Writable>] Project Project, string Name)
                {
                    private Project Execute([Scoped] Lease lease)
                    {
                        var updated = Project with { Name = Name };
                        lease.Stage(updated);
                        return updated;
                    }
                }
            }
        }

        [Step] public sealed partial record StageRename(int Id, string Name)
        {
            private IStep<Project> Execute()
                => Projects.GetById(Id).Do(project => Projects.CanWrite(project)).Then(project => Projects.Write.StageName(project, Name));
        }

        public static partial class Operators
        {
            [Step]
            public sealed partial record Transaction<T>(IStep<T> Next)
            {
                private IStep<T> Execute() => Using(Transactions.Begin(), lease => Provide(Next, lease).Do(_ => Transactions.Commit(lease)));
            }
        }

        public sealed record ProjectLock(int Id);

        public sealed class LockStore
        {
            public ProjectLock Take(int id) => new(id);

            public void Release(ProjectLock projectLock) { }
        }

        public static partial class Projects
        {
            [Step]
            public readonly partial record struct Lock(int Id)
            {
                private ProjectLock Execute(LockStore locks) => locks.Take(Id);
            }
        }

        public static partial class Projects
        {
            [Step]
            public readonly partial record struct Unlock(ProjectLock Lock)
            {
                private void Execute(LockStore locks) => locks.Release(Lock);
            }
        }

        public static partial class Files
        {
            [Step]
            public readonly partial record struct Import(string Path)
            {
                private Result<Project> Execute()
                    => Path.Length > 0 ? Ok(new Project(1, Path, true)) : Error(new StoreBusy());
            }
        }

        public static partial class Files
        {
            [Step]
            public readonly partial record struct Delete(string Path)
            {
                private void Execute() { }
            }
        }

        public sealed class Counter
        {
            public int Calls { get; private set; }

            public void RecordCall() => Calls++;
        }
        """;

    // The guide "Best Practices" compares the steps above with these.
    public const string BestPractices = """
        public sealed class ConnectionLostException : Exception;

        public static partial class Projects
        {
            [Step]
            public readonly partial record struct GetBySlug(string Slug)
            {
                private Result<Project> Execute()
                    => Slug.Length > 0 ? Ok(new Project(1, Slug, true)) : Error(new ProjectNotFound(0));
            }
        }

        public static partial class Projects
        {
            [Step]
            public readonly partial record struct GetWritableBySlug(string Slug)
            {
                [return: Proves<Writable>]
                private Result<Project> Execute()
                    => Slug.Length > 0 ? Ok(new Project(1, Slug, true)) : Error(new ProjectNotFound(0));
            }
        }

        public static partial class Projects
        {
            public static partial class Write
            {
                [Step]
                public readonly partial record struct Update(int Id, string Name, bool Create)
                {
                    private Project Execute() => new(Id, Name, Create);
                }
            }
        }

        public static partial class Projects
        {
            public static partial class Write
            {
                [Step]
                public readonly partial record struct ImportName(int Id, string Name)
                {
                    private Project Execute() => new(Id, Name, true);
                }
            }
        }

        public static partial class Projects
        {
            [Step]
            public readonly partial record struct GetStoredById(int Id)
            {
                private async ValueTask<Project> Execute(AppDbContext database, CancellationToken cancellationToken)
                {
                    await database.Database.BeginTransactionAsync(cancellationToken);
                    return new Project(Id, "Stored", true);
                }
            }
        }
        """;

    public const string MissingCondition = """
        public sealed class Positive;
        public sealed record NotPositive;

        public static partial class Items
        {
            [Step]
            public sealed partial record CheckQuantity([Ensures<Positive>] int Quantity)
            {
                private static bool IsPositive([Proves<Positive>] int quantity) => quantity > 0;

                private IStep<Unit> Execute() => IsPositive(Quantity) ? Ok() : Error(new NotPositive());
            }

            public static partial class Write
            {
                [Step]
                public readonly partial record struct Reserve([Requires<Positive>] int Quantity = 1)
                {
                    private int Execute() => Quantity;
                }
            }
        }
        """;

    public const string Hosting = """
        public static partial class Projects
        {
            public static partial class Write
            {
                [Step]
                public readonly partial record struct Create(string Name)
                {
                    private Project Execute(ProjectStore store) => store.Create(Name);
                }
            }
        }
        """;

    // Stand-ins for the Entity Framework Core and OpenTelemetry calls in the guides.
    public const string OtherLibraries = """
        public static class OtherLibraryExtensions
        {
            public static void AddHttpClient<T>(this IServiceCollection services, Action<HttpClient> configure) { }

            public static Telemetry AddOpenTelemetry(this IServiceCollection services) => new();

            public static async Task<T?> FirstOrDefaultAsync<T>(
                this IQueryable<T> source,
                System.Linq.Expressions.Expression<Func<T, bool>> predicate,
                CancellationToken cancellationToken)
            {
                await Task.Yield();
                return source.FirstOrDefault(predicate);
            }
        }

        public sealed class Telemetry
        {
            public Telemetry WithTracing(Action<Telemetry> configure) => this;

            public Telemetry AddSource(string name) => this;

            public static string? MeterName { get; private set; }

            public Telemetry WithMetrics(Action<Telemetry> configure)
            {
                configure(this);
                return this;
            }

            public Telemetry AddMeter(string name)
            {
                MeterName = name;
                return this;
            }
        }

        public interface IDbContextTransaction : IDisposable, IAsyncDisposable
        {
            Task CommitAsync(CancellationToken cancellationToken);
        }

        public sealed class ChangeTracker
        {
            public void Clear() { }
        }

        public sealed class DatabaseFacade
        {
            public Task<IDbContextTransaction> BeginTransactionAsync(CancellationToken cancellationToken)
                => throw new NotSupportedException();
        }

        public sealed class AppDbContext
        {
            public ChangeTracker ChangeTracker { get; } = new();

            public DatabaseFacade Database { get; } = new();

            public IQueryable<T> Set<T>() => Enumerable.Empty<T>().AsQueryable();
        }
        """;
}
