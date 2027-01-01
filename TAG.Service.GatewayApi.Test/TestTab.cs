using System.Net.WebSockets;
using System.Text;
using Waher.Content;
using Waher.IoTGateway;

namespace TAG.Service.GatewayApi.Test
{
	/// <summary>
	/// Tab with an open page, that receives events from the server, as the script in <c>/Events.js</c> does.
	/// </summary>
	internal sealed class TestTab : IDisposable
	{
		private readonly ClientWebSocket socket = new();
		private readonly CancellationTokenSource timeout = new(TestEnvironment.MaxWait);

		private TestTab()
		{
			this.socket.Options.AddSubProtocol("ls");
		}

		/// <summary>
		/// Opens a page in a new tab.
		/// </summary>
		/// <param name="Link">Link to the page.</param>
		/// <returns>Tab, registered on the server.</returns>
		public static async Task<TestTab> Open(string Link)
		{
			TestTab Result = new();
			string TabId = Guid.NewGuid().ToString();
			Uri Location = TestEnvironment.CreateUrl(Link);
			UriBuilder Events = new(TestEnvironment.CreateUrl("/ClientEventsWS")) { Scheme = "ws" };

			await Result.socket.ConnectAsync(Events.Uri, Result.timeout.Token);

			string Request = JSON.Encode(new Dictionary<string, object>()
			{
				{ "cmd", "Register" },
				{ "tabId", TabId },
				{ "location", Location.AbsoluteUri }
			}, false);

			await Result.socket.SendAsync(Encoding.UTF8.GetBytes(Request), WebSocketMessageType.Text, true, Result.timeout.Token);
			await TestEnvironment.WaitUntil(() => ClientEvents.GetTabIDsForLocation(Location.LocalPath).Contains(TabId));

			return Result;
		}

		/// <summary>
		/// Waits for the event that tells the page that the login has ended.
		/// </summary>
		/// <returns>Result shown on the page.</returns>
		public async Task<CodeResult> GetResult()
		{
			byte[] Buffer = new byte[65536];

			while (true)
			{
				WebSocketReceiveResult Message = await this.socket.ReceiveAsync(Buffer, this.timeout.Token);

				Assert.AreEqual(WebSocketMessageType.Text, Message.MessageType);
				Assert.IsTrue(Message.EndOfMessage);

				if (JSON.Parse(Encoding.UTF8.GetString(Buffer, 0, Message.Count)) is Dictionary<string, object> Event &&
					Event.TryGetValue("type", out object? Type) &&
					Type is "SmsLoginEnded")
				{
					Dictionary<string, object> Data = (Dictionary<string, object>)Event["data"];
					return new CodeResult((bool)Data["Ok"], (bool)Data["Ended"], (string)Data["Message"]);
				}
			}
		}

		/// <summary>
		/// Closes the tab.
		/// </summary>
		public void Dispose()
		{
			this.socket.Dispose();
			this.timeout.Dispose();
		}
	}
}
