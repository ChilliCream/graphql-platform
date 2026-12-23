using HotChocolate.Types;
using HotChocolate.StarWars.Models;

namespace HotChocolate.StarWars.Types;

public class CharacterType : InterfaceType<ICharacter>
{
    protected override void Configure(IInterfaceTypeDescriptor<ICharacter> descriptor)
    {
        descriptor.Name("Character");

        descriptor.Field(f => f.Id)
            .Type<NonNullType<IdType>>();

        descriptor.Field(f => f.Name)
            .Type<NonNullType<StringType>>();

        descriptor
            .Field(f => f.Friends)
            .UsePaging<CharacterType>()
            .Resolve(async ctx =>
            {
                await Task.Delay(250).ConfigureAwait(false);
                return ctx.Parent<ICharacter>().Friends;
            });

        descriptor.Field(f => f.AppearsIn)
            .Type<ListType<EpisodeType>>();

        descriptor.Field(f => f.Traits)
            .Type<AnyType>();

        descriptor.Field(f => f.Height)
            .Type<FloatType>()
            .Argument("unit", a => a.Type<EnumType<Unit>>());
    }
}
