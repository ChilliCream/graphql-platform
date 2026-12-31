global using static Transactions.OperatorsExtensions;
using Foam;

namespace Transactions;

[Step]
internal sealed partial record EnsureProject(int Id, string Name)
{
    private IStep<Project> Execute()
        => Transaction(
            Projects
                .GetById(Id)
                .OrElse(error =>
                    error switch
                    {
                        ProjectNotFound missing => Projects.Write.Create(missing.Id, Name),
                        _ => error
                    }
                ));
}
