using Waher.Events;

namespace TAG.Service.GatewayApi.Test
{
	/// <summary>
	/// Keeps events that are logged, so that the tests can check them.
	/// </summary>
	public sealed class EventCollector : EventSink
	{
		private readonly List<Event> events = [];

		/// <summary>
		/// Keeps events that are logged, so that the tests can check them.
		/// </summary>
		public EventCollector()
			: base("Event Collector")
		{
		}

		/// <summary>
		/// Queues an event to be output.
		/// </summary>
		/// <param name="Event">Event to queue.</param>
		public override Task Queue(Event Event)
		{
			lock (this.events)
			{
				this.events.Add(Event);
			}

			return Task.CompletedTask;
		}

		/// <summary>
		/// Removes all events.
		/// </summary>
		public void Clear()
		{
			lock (this.events)
			{
				this.events.Clear();
			}
		}

		/// <summary>
		/// Gets events, in the order they were logged.
		/// </summary>
		/// <param name="EventId">Event ID</param>
		/// <param name="Object">Object. If null, events are returned regardless of object.</param>
		/// <returns>Events found.</returns>
		public Event[] GetEvents(string EventId, string? Object = null)
		{
			lock (this.events)
			{
				return [.. this.events.Where((Event) => Event.EventId == EventId && (Object is null || Event.Object == Object))];
			}
		}
	}
}
