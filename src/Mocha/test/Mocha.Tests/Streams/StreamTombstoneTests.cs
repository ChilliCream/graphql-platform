using System.Collections.Concurrent;
using System.Text;
using Microsoft.Extensions.DependencyInjection;

namespace Mocha.Tests.Streams
{
    public sealed class StreamTombstoneTests
    {
        private static CancellationToken TestToken => TestContext.Current.CancellationToken;

        [Theory]
        [InlineData("customer-42")]
        [InlineData("")]
        public async Task ProcessAsync_Should_HandleTheDeletedKey_When_TheRecordIsATombstone(string key)
        {
            // arrange
            var handled = new Recorder();
            await using var app = await StartAsync(handled, typeof(CustomerDeletedHandler));
            var record = app.CreateTombstoneRecord<Customer>(Encoding.UTF8.GetBytes(key));

            // act
            var isHandled = await app.Endpoint.RunAsync(record, TestToken);

            // assert
            Assert.True(isHandled);
            Assert.Equal(["customer:" + key], handled.Values);
        }

        [Fact]
        public async Task ProcessAsync_Should_UseTheFirstNamedType_When_TwoHandlersTakeItsTombstone()
        {
            // arrange
            var handled = new Recorder();
            await using var app = await StartAsync(
                handled,
                typeof(PartyDeletedHandler),
                typeof(CustomerDeletedHandler));
            var record = app.CreateTombstoneRecord<Customer>("a"u8.ToArray());

            // act
            await app.Endpoint.RunAsync(record, TestToken);

            // assert
            Assert.Equal(["customer:a"], handled.Values);
        }

        [Fact]
        public async Task ProcessAsync_Should_UseAnEnclosedType_When_OnlyItsTombstoneIsTaken()
        {
            // arrange
            var handled = new Recorder();
            await using var app = await StartAsync(handled, typeof(PartyDeletedHandler));
            var party = app.Runtime.Messages.GetMessageType(typeof(IParty))!.Identity;
            var record = app.CreateTombstoneRecord<IParty>("a"u8.ToArray()) with
            {
                MessageType = "urn:message:unknown",
                EnclosedMessageTypes = ["urn:message:unknown", party]
            };

            // act
            await app.Endpoint.RunAsync(record, TestToken);

            // assert
            Assert.Equal(["party:a"], handled.Values);
        }

        [Fact]
        public async Task ProcessAsync_Should_DeleteTheDefaultType_When_TheRecordNamesNoType()
        {
            // arrange
            var handled = new Recorder();
            await using var app = await FakeStreamBus.StartAsync(
                t => t.Stream(
                    "customers",
                    "billing",
                    stream =>
                    {
                        stream.StartFrom = StreamPosition.Earliest;
                        stream.DefaultMessageType = typeof(Customer);
                        stream.ConsumerIdentities.Add(typeof(CustomerDeletedHandler));
                    }),
                b => b.AddEventHandler<CustomerDeletedHandler>(),
                services => services.AddSingleton(handled));
            var record = new FakeRecord(0, 0, Body: null) { Key = "a"u8.ToArray() };

            // act
            await app.Endpoint.RunAsync(record, TestToken);

            // assert
            Assert.Equal(["customer:a"], handled.Values);
        }

        [Fact]
        public async Task ProcessAsync_Should_HandleTheTombstoneOfADerivedType_When_TheBaseIsTaken()
        {
            // arrange
            var handled = new Recorder();
            await using var app = await StartAsync(
                handled,
                b => b.AddMessage<Vip>(_ => { }),
                typeof(CustomerDeletedHandler));
            var record = app.CreateTombstoneRecord<Vip>("a"u8.ToArray());

            // act
            await app.Endpoint.RunAsync(record, TestToken);

            // assert
            Assert.Equal(["customer:a"], handled.Values);
        }

        [Fact]
        public async Task ProcessAsync_Should_HandleTheTombstone_When_TheDefaultTypeIsADerivedType()
        {
            // arrange
            var handled = new Recorder();
            await using var app = await FakeStreamBus.StartAsync(
                t => t.Stream(
                    "customers",
                    "billing",
                    stream =>
                    {
                        stream.StartFrom = StreamPosition.Earliest;
                        stream.DefaultMessageType = typeof(Vip);
                        stream.ConsumerIdentities.Add(typeof(CustomerDeletedHandler));
                    }),
                b => b.AddEventHandler<CustomerDeletedHandler>(),
                services => services.AddSingleton(handled));
            var record = new FakeRecord(0, 0, Body: null) { Key = "a"u8.ToArray() };

            // act
            await app.Endpoint.RunAsync(record, TestToken);

            // assert
            Assert.Equal(["customer:a"], handled.Values);
        }

        [Fact]
        public async Task ProcessAsync_Should_ReportAnUnreadableMessage_When_TheKeyIsNotUtf8()
        {
            // arrange
            var handled = new Recorder();
            await using var app = await StartAsync(handled, typeof(CustomerDeletedHandler));
            var record = app.CreateTombstoneRecord<Customer>([0x61, 0xFF]);

            // act
            var error = await Assert.ThrowsAsync<UnreadableMessageException>(
                async () => await app.Endpoint.RunAsync(record, TestToken));

            // assert
            Assert.IsType<DecoderFallbackException>(error.InnerException);
            Assert.Empty(handled.Values);
        }

        [Fact]
        public async Task ProcessAsync_Should_TellTheTypesApart_When_TwoHaveTheSameNameInTwoNamespaces()
        {
            // arrange
            var handled = new Recorder();
            await using var app = await StartAsync(
                handled,
                typeof(CustomerDeletedHandler),
                typeof(ArchivedCustomerDeletedHandler));

            // act
            await app.Endpoint.RunAsync(
                app.CreateTombstoneRecord<Archive.Customer>("archived"u8.ToArray()),
                TestToken);
            await app.Endpoint.RunAsync(app.CreateTombstoneRecord<Customer>("current"u8.ToArray()), TestToken);

            // assert
            Assert.Equal(["archive:archived", "customer:current"], handled.Values);
        }

        [Fact]
        public async Task StartAsync_Should_DeriveTheIdentity_When_TheDeletedTypeHasOneSetByHand()
        {
            // arrange
            await using var app = await StartAsync(
                new Recorder(),
                b => b.AddMessage<Customer>(m => m.Extend().Configuration.Identity = "urn:message:crm:client"),
                typeof(CustomerDeletedHandler));

            // act
            var identity = app.Runtime.Messages.GetMessageType(typeof(Tombstone<Customer>))!.Identity;

            // assert
            Assert.Equal("urn:message:mocha:tombstone[urn:message:crm:client]", identity);
        }

        [Fact]
        public async Task ProcessAsync_Should_HandleTheTombstone_When_TheBusIsAotCompatible()
        {
            // arrange
            var handled = new Recorder();
            // The registrations that the source generator writes, the deleted type after its tombstone.
            await using var app = await StartAsync(
                handled,
                b =>
                {
                    b.ModifyOptions(o => o.IsAotCompatible = true);
                    b.AddMessage<Tombstone<Customer>>(
                        m => m.AddSerializer(new TombstoneSerializer<Customer>()));
                    b.AddMessage<Customer>(m => m.Extend().Configuration.EnclosedTypes = [typeof(Customer)]);
                },
                typeof(CustomerDeletedHandler));
            var record = app.CreateTombstoneRecord<Customer>("a"u8.ToArray());

            // act
            await app.Endpoint.RunAsync(record, TestToken);

            // assert
            Assert.Equal(["customer:a"], handled.Values);
        }

        [Theory]
        [InlineData("application/json")]
        [InlineData("application/x-mocha-tombstone")]
        public async Task ProcessAsync_Should_NotDeleteTheKey_When_ARecordWithAValueNamesATombstone(
            string contentType)
        {
            // arrange
            var handled = new Recorder();
            await using var app = await StartAsync(handled, typeof(CustomerDeletedHandler));
            var record = app.CreateRecord(new Customer()) with
            {
                Body = "{\"Key\":\"b\"}"u8.ToArray(),
                Key = "a"u8.ToArray(),
                ContentType = contentType,
                MessageType = app.Runtime.GetMessageType(typeof(Tombstone<Customer>)).Identity
            };

            // act
            var isHandled = await app.Endpoint.RunAsync(record, TestToken);

            // assert
            Assert.False(isHandled);
            Assert.Empty(handled.Values);
            Assert.Equal(1, app.Endpoint.PassedOver);
        }

        [Fact]
        public async Task ProcessAsync_Should_UseTheNextName_When_ARecordWithAValueNamesATombstoneFirst()
        {
            // arrange
            var handled = new Recorder();
            await using var app = await StartAsync(
                handled,
                typeof(CustomerDeletedHandler),
                typeof(CustomerHandler));
            var record = app.CreateRecord(new Customer());

            // act
            await app.Endpoint.RunAsync(
                record with
                {
                    MessageType = app.Runtime.GetMessageType(typeof(Tombstone<Customer>)).Identity,
                    EnclosedMessageTypes = [record.MessageType!]
                },
                TestToken);

            // assert
            Assert.Equal(["updated"], handled.Values);
        }

        [Fact]
        public void Tombstone_Should_Fail_When_TheKeyIsNull()
        {
            // act
            var error = Assert.Throws<ArgumentNullException>(() => new Tombstone<Customer>(null!));

            // assert
            Assert.Equal("The key of a tombstone must not be null. (Parameter 'Key')", error.Message);
        }

        private static Task<FakeStreamBus> StartAsync(Recorder handled, params Type[] handlers)
            => StartAsync(handled, configureBus: null, handlers);

        private static Task<FakeStreamBus> StartAsync(
            Recorder handled,
            Action<IMessageBusHostBuilder>? configureBus,
            params Type[] handlers)
            => FakeStreamBus.StartAsync(
                t => t.Stream(
                    "customers",
                    "billing",
                    stream =>
                    {
                        stream.StartFrom = StreamPosition.Earliest;

                        foreach (var handler in handlers)
                        {
                            stream.ConsumerIdentities.Add(handler);
                        }
                    }),
                b =>
                {
                    configureBus?.Invoke(b);

                    if (handlers.Contains(typeof(CustomerDeletedHandler)))
                    {
                        b.AddEventHandler<CustomerDeletedHandler>();
                    }

                    if (handlers.Contains(typeof(CustomerHandler)))
                    {
                        b.AddEventHandler<CustomerHandler>();
                    }

                    if (handlers.Contains(typeof(PartyDeletedHandler)))
                    {
                        b.AddEventHandler<PartyDeletedHandler>();
                    }

                    if (handlers.Contains(typeof(ArchivedCustomerDeletedHandler)))
                    {
                        b.AddEventHandler<ArchivedCustomerDeletedHandler>();
                    }
                },
                services => services.AddSingleton(handled));

        public interface IParty;

        public record Customer : IParty;

        public sealed record Vip : Customer;

        public sealed class Recorder
        {
            private readonly ConcurrentQueue<string> _values = new();

            public IEnumerable<string> Values => _values;

            public void Handle(string value) => _values.Enqueue(value);
        }

        public sealed class CustomerDeletedHandler(Recorder recorder) : IEventHandler<Tombstone<Customer>>
        {
            public ValueTask HandleAsync(Tombstone<Customer> message, CancellationToken cancellationToken)
            {
                recorder.Handle("customer:" + message.Key);
                return default;
            }
        }

        public sealed class CustomerHandler(Recorder recorder) : IEventHandler<Customer>
        {
            public ValueTask HandleAsync(Customer message, CancellationToken cancellationToken)
            {
                recorder.Handle("updated");
                return default;
            }
        }

        public sealed class PartyDeletedHandler(Recorder recorder) : IEventHandler<Tombstone<IParty>>
        {
            public ValueTask HandleAsync(Tombstone<IParty> message, CancellationToken cancellationToken)
            {
                recorder.Handle("party:" + message.Key);
                return default;
            }
        }

        public sealed class ArchivedCustomerDeletedHandler(Recorder recorder)
            : IEventHandler<Tombstone<Archive.Customer>>
        {
            public ValueTask HandleAsync(
                Tombstone<Archive.Customer> message,
                CancellationToken cancellationToken)
            {
                recorder.Handle("archive:" + message.Key);
                return default;
            }
        }
    }
}

namespace Mocha.Tests.Streams.Archive
{
    public sealed record Customer;
}
