using Foam;
using static Transactions.Steps;

namespace Transactions;

[Step]
internal sealed partial record EnsureProject(int Id, string Name)
{
    private IStep<Project> Execute()
        => Transaction(
            GetProjectById(Id)
                .OrElse(error =>
                    error switch
                    {
                        ProjectNotFound missing => CreateProject(missing.Id, Name),
                        _ => error
                    }
                ));
}
