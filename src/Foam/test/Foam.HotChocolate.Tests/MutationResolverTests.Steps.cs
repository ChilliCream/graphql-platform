namespace Foam.HotChocolate.Tests;

public sealed partial class MutationResolverTests
{
    // Each text and number that must not reach the client is "secret" or 7041.
    private const string Steps =
        """
        using System;
        using System.Collections;
        using System.Collections.Generic;
        using System.Linq;
        using Foam;
        using HotChocolate;
        using HotChocolate.Types;
        using static Board.Steps;
        using static Foam.Flow;

        namespace Board;

        // A schema needs a query field.
        [QueryType]
        public static partial class Queries
        {
            public static int GetVersion() => 1;
        }

        public sealed record Project(int Id, string Name);

        public sealed record ProjectNotFound(int Id);

        public sealed record AccessDenied(int Id);

        public sealed record ProjectClosed(int Id);

        public sealed record ProjectFrozen(int Id);

        public sealed record ProjectStale(int Id);

        public sealed record QuotaExceeded(int Limit, string Message);

        public sealed record SeatTaken(int Seat, string Message);

        public sealed record ProjectLocked(string? Message);

        public record AnyShelfError(int Shelf);

        public sealed record ShelfMissing(int Shelf, string Room) : AnyShelfError(Shelf);

        public sealed record ShelfOnFire(int Shelf, string Secret) : AnyShelfError(Shelf);

        public interface INameConflict
        {
            string Message { get; }
        }

        public sealed record NameTaken(string Message, string Secret) : INameConflict;

        public sealed record Missing<T>(int Id);

        public sealed class StoreException(string message) : Exception(message)
        {
            public string Host => "secret";
        }

        public interface ITraceable
        {
            string Message { get; }

            string? StackTrace { get; }
        }

        public sealed record NothingThrown(string Message, string? StackTrace) : ITraceable;

        public sealed class TraceableException(string message) : Exception(message), ITraceable;

        public sealed record CauseIsProperty(int Id, Exception Cause, IReadOnlyList<StoreException?>? Causes)
        {
            public Exception GetInnerCause() => Cause;
        }

        public sealed record MessageIsIgnored([property: GraphQLIgnore] string Message);

        public sealed record MessageIsNumber(int Message);

        public enum StoreProblem
        {
            Closed = 7041
        }

        public delegate string ReadProblem();

        public sealed class ProblemList : IEnumerable<string>
        {
            public IEnumerator<string> GetEnumerator() => Enumerable.Repeat("secret", 1).GetEnumerator();

            IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        }

        // Hot Chocolate puts the types that this method returns into the union, and not the type itself.
        public sealed record ProblemFactory(string Secret)
        {
            public static AccessDenied CreateErrorFrom(StoreException exception) => new(1);
        }

        [Step]
        public readonly partial record struct RenameProject(int Id, string Name)
        {
            private Result<Project> Execute()
            {
                if (Name.Length == 0)
                {
                    return Error(new AccessDenied(Id));
                }
                return Id is 1 or 2 ? Ok(new Project(Id, Name)) : Error(new ProjectNotFound(Id));
            }
        }

        [Step]
        public readonly partial record struct ArchiveProject(int Id)
        {
            private Result<Project> Execute()
                => Id is 1 or 2 ? Ok(new Project(Id, "Archive")) : Error(new ProjectNotFound(Id));
        }

        [Step]
        public readonly partial record struct CheckProject(int Id)
        {
            private Result<Project> Execute()
                => Id switch
                {
                    1 => Ok(new Project(Id, "Launch")),
                    2 => Error(new AccessDenied(Id)),
                    3 => Error(new ProjectClosed(Id)),
                    4 => Error(new ProjectFrozen(Id)),
                    5 => Error(new ProjectLocked("Ada locked the project.")),
                    6 => Error(new ProjectStale(Id)),
                    _ => Error(new QuotaExceeded(5, "The limit is 5."))
                };
        }

        [Step]
        public readonly partial record struct CountProjects
        {
            private int Execute() => 2;
        }

        [Step]
        public readonly partial record struct GetProjectNumber(int Id)
        {
            private Result<int> Execute() => Id is 1 or 2 ? Ok(Id) : Error(new ProjectNotFound(Id));
        }

        [Step]
        public readonly partial record struct ReserveSeat(int Id)
        {
            private Result<int> Execute()
                => Id switch
                {
                    1 => Ok(1),
                    2 => Error(new QuotaExceeded(5, "The limit is 5.")),
                    _ => Error(new SeatTaken(Id, "The seat is taken."))
                };
        }

        [Step]
        public readonly partial record struct LockWithMessage
        {
            private Result<int> Execute() => Error(new ProjectLocked("Ada locked the project."));
        }

        [Step]
        public readonly partial record struct LockWithNullMessage
        {
            private Result<int> Execute() => Error(new ProjectLocked(null));
        }

        [Step]
        public readonly partial record struct LockWithBlankMessage
        {
            private Result<int> Execute() => Error(new ProjectLocked(" \n"));
        }

        [Step]
        public readonly partial record struct CheckShelf(int Problem)
        {
            private Result<int> Execute()
                => Problem switch
                {
                    0 => Error<AnyShelfError>(new AnyShelfError(1)),
                    1 => Error<AnyShelfError>(new ShelfOnFire(1, "secret")),
                    _ => Error(new ShelfMissing(1, "Hall"))
                };
        }

        [Step]
        public sealed partial record FindMissingShelf
        {
            private IStep<int> Execute() => CheckShelf(2);
        }

        [Step]
        public sealed partial record FindShelfError
        {
            private IStep<int> Execute() => CheckShelf(0);
        }

        [Step]
        public sealed partial record FindHiddenShelfError
        {
            private IStep<int> Execute() => CheckShelf(1);
        }

        [Step]
        public readonly partial record struct CheckForm(string Secret)
        {
            private Result<int> Execute() => Error(Secret);
        }

        [Step]
        public sealed partial record CheckForms
        {
            private IStep<int> Execute()
                => from forms in Validate(CheckForm("secret"), CheckForm("secret too"))
                   select 1;
        }

        [Step]
        public readonly partial record struct FailWithInterface
        {
            private Result<int> Execute() => Error<INameConflict>(new NameTaken("The name is taken.", "secret"));
        }

        [Step]
        public readonly partial record struct FailWithGenericError
        {
            private Result<int> Execute() => Error(new Missing<string>(1));
        }

        [Step]
        public readonly partial record struct FailWithException
        {
            private Result<int> Execute() => Error(new StoreException("secret"));
        }

        [Step]
        public readonly partial record struct FailWithExceptionAsInterface(bool IsThrown)
        {
            private Result<int> Execute()
            {
                if (!IsThrown)
                {
                    return Error<ITraceable>(new NothingThrown("Nothing was thrown.", null));
                }

                try
                {
                    throw new TraceableException("secret");
                }
                catch (TraceableException exception)
                {
                    return Error<ITraceable>(exception);
                }
            }
        }

        [Step]
        public readonly partial record struct FailWithCause
        {
            private Result<int> Execute() => Error(new CauseIsProperty(1, new StoreException("secret"), null));
        }

        [Step]
        public readonly partial record struct FailWithIgnoredMessage
        {
            private Result<int> Execute() => Error(new MessageIsIgnored("secret"));
        }

        [Step]
        public readonly partial record struct FailWithNumberMessage
        {
            private Result<int> Execute() => Error(new MessageIsNumber(7041));
        }

        [Step]
        public readonly partial record struct FailWithText
        {
            private Result<int> Execute() => Error("secret");
        }

        [Step]
        public readonly partial record struct FailWithTextOrRecord(bool Text)
        {
            private Result<int> Execute() => Text ? Error("secret") : Error(new ProjectNotFound(3));
        }

        [Step]
        public readonly partial record struct FailWithNumber
        {
            private Result<int> Execute() => Error(7041L);
        }

        [Step]
        public readonly partial record struct FailWithArray
        {
            private Result<int> Execute() => Error(new[] { "secret" });
        }

        [Step]
        public readonly partial record struct FailWithTuple
        {
            private Result<int> Execute() => Error(("secret", 7041));
        }

        [Step]
        public readonly partial record struct FailWithEnum
        {
            private Result<int> Execute() => Error(StoreProblem.Closed);
        }

        [Step]
        public readonly partial record struct FailWithCollection
        {
            private Result<int> Execute() => Error(new ProblemList());
        }

        [Step]
        public readonly partial record struct FailWithDelegate
        {
            private Result<int> Execute() => Error(new ReadProblem(static () => "secret"));
        }

        [Step]
        public readonly partial record struct FailWithSystemType
        {
            private Result<int> Execute() => Error(new Uri("https://secret"));
        }

        [Step]
        public readonly partial record struct FailWithAnyException
        {
            private Result<int> Execute() => Error<Exception>(new StoreException("secret"));
        }

        [Step]
        public readonly partial record struct FailWithFactory
        {
            private Result<int> Execute() => Error(new ProblemFactory("secret"));
        }

        [Step]
        public sealed partial record RunChild(IStep<int> Child)
        {
            private IStep<int> Execute() => Child;
        }
        """;
}
