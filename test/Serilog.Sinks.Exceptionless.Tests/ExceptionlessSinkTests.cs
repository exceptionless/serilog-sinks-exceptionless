using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Exceptionless;
using Exceptionless.Dependency;
using Exceptionless.Models;
using Exceptionless.Queue;
using Serilog.Core;
using Xunit;

namespace Serilog.Sinks.Exceptionless.Tests
{
    public class ExceptionlessSinkTests
    {
        [Fact]
        public async Task EmitBatchAsync_ExceptionLoggedTwice_SendsErrorThenLogEntry()
        {
            // Arrange
            var exception = new InvalidOperationException("Order failed");

            // Act
            var events = await GetSubmittedEventsAsync(log =>
            {
                log.Error(exception, "Request failed");
                log.ForContext(Constants.SourceContextPropertyName, "Acme.Orders").Fatal(exception, "Could not save order {OrderId}", 42);
            });

            // Assert
            Assert.Equal(2, events.Count);

            Assert.Equal(Event.KnownTypes.Error, events[0].Type);
            Assert.Equal("Request failed", events[0].Message);
            Assert.True(events[0].Data.ContainsKey(Event.KnownDataKeys.Error));

            Assert.Equal(Event.KnownTypes.Log, events[1].Type);
            Assert.Equal("Could not save order 42", events[1].Message);
            Assert.Equal("Acme.Orders", events[1].Source);
            Assert.Equal("Fatal", events[1].Data[Event.KnownDataKeys.Level]);
            Assert.Equal(42, events[1].Data["OrderId"]);
            Assert.Equal(exception.ToString(), events[1].Data["Exception"]);
            Assert.Contains(Event.KnownTags.Critical, events[1].Tags);
        }

        [Fact]
        public async Task EmitBatchAsync_InnerExceptionAlreadyReported_SendsLogEntryWithOuterException()
        {
            // Arrange
            var inner = new InvalidOperationException("Order failed");
            var outer = new ApplicationException("Checkout failed", inner);

            // Act
            var events = await GetSubmittedEventsAsync(log =>
            {
                log.Error(inner, "Request failed");
                log.Error(outer, "Could not check out");
            });

            // Assert
            Assert.Equal(2, events.Count);
            Assert.Equal(Event.KnownTypes.Log, events[1].Type);
            Assert.Equal("Could not check out", events[1].Message);
            Assert.Equal(outer.ToString(), events[1].Data["Exception"]);
        }

        [Fact]
        public async Task EmitBatchAsync_AggregateWithUnreportedException_SendsUnreportedExceptionAsError()
        {
            // Arrange
            var reported = new InvalidOperationException("Order failed");
            var unreported = new ApplicationException("Payment failed");

            // Act
            var events = await GetSubmittedEventsAsync(log =>
            {
                log.Error(reported, "Request failed");
                log.Error(new AggregateException(reported, unreported), "Could not check out");
                log.Error(new AggregateException(reported, unreported), "Could not retry");
            });

            // Assert
            Assert.Equal(3, events.Count);

            Assert.Equal(Event.KnownTypes.Error, events[1].Type);
            Assert.Equal("Could not check out", events[1].Message);

            Assert.Equal(Event.KnownTypes.Log, events[2].Type);
            Assert.Equal("Could not retry", events[2].Message);
        }

        private static async Task<List<Event>> GetSubmittedEventsAsync(Action<ILogger> write)
        {
            var queue = new InMemoryEventQueue();
            using var client = new ExceptionlessClient(config =>
            {
                config.ApiKey = "LOCAL_TEST_API_KEY_000000000000";
                config.Resolver.Register<IEventQueue>(queue);
            });

            // Disposing the logger flushes the sink's batch.
            await using (var log = new LoggerConfiguration().WriteTo.Exceptionless(client: client).CreateLogger())
                write(log);

            return queue.Events;
        }

        private sealed class InMemoryEventQueue : IEventQueue
        {
            public List<Event> Events { get; } = new List<Event>();

            public event EventHandler<EventsPostedEventArgs> EventsPosted { add { } remove { } }

            public void Enqueue(Event ev) => Events.Add(ev);

            public Task ProcessAsync() => Task.CompletedTask;

            public void SuspendProcessing(TimeSpan? duration = null, bool discardFutureQueuedItems = false, bool clearQueue = false) { }

            public void Dispose() { }
        }
    }
}
