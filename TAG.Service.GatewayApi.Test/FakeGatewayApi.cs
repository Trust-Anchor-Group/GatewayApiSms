using System.Security.Cryptography.X509Certificates;
using System.Text;
using Waher.Content;
using Waher.Content.Json;
using Waher.Content.Posters;
using Waher.Runtime.Inventory;

namespace TAG.Service.GatewayApi.Test
{
	/// <summary>
	/// SMS message that would have been sent.
	/// </summary>
	/// <param name="Server">Name of the server the message was posted to.</param>
	/// <param name="Sender">Sender</param>
	/// <param name="Recipients">Phone numbers, without plus signs.</param>
	/// <param name="Text">Text</param>
	public sealed record SmsMessage(string Server, string Sender, string[] Recipients, string Text)
	{
		/// <summary>
		/// The six digits the text begins with.
		/// </summary>
		public string Code => this.Text[..6];

		/// <summary>
		/// Link in the text, or null if there is none. It occupies a row of its own.
		/// </summary>
		public Uri? Link => this.Text.Split('\n').Where((Row) => Row.StartsWith("http")).Select((Row) => new Uri(Row)).SingleOrDefault();
	}

	/// <summary>
	/// Takes the place of GatewayAPI.com. Messages do not leave the computer. They are kept here, so that the tests can read them.
	/// </summary>
	public sealed class FakeGatewayApi : PosterBase
	{
		private static readonly List<SmsMessage> messages = [];
		private static Exception? error = null;

		/// <summary>
		/// Method called when a message has been received by the user, before the service is informed that it has been sent.
		/// </summary>
		public static Func<SmsMessage, Task>? Received { get; set; }

		/// <summary>
		/// Supported URI schemes.
		/// </summary>
		public override string[] UriSchemes => ["https"];

		/// <summary>
		/// Number of messages received during the current test.
		/// </summary>
		public static int NrMessages
		{
			get
			{
				lock (messages)
				{
					return messages.Count;
				}
			}
		}

		/// <summary>
		/// Gets the messages to a phone number received during the current test.
		/// </summary>
		/// <param name="Number">Phone number, in international number format.</param>
		/// <returns>Messages</returns>
		public static SmsMessage[] GetMessages(string Number)
		{
			lock (messages)
			{
				return [.. messages.Where((Message) => Message.Recipients.Contains(Number[1..]))];
			}
		}

		/// <summary>
		/// Forgets all messages, and accepts new messages.
		/// </summary>
		public static void Reset()
		{
			lock (messages)
			{
				messages.Clear();
				error = null;
			}

			Received = null;
		}

		/// <summary>
		/// Refuses messages.
		/// </summary>
		/// <param name="Reason">Reason returned.</param>
		public static void RefuseMessages(string Reason)
		{
			lock (messages)
			{
				error = new IOException(Reason);
			}
		}

		/// <summary>
		/// If the poster is able to post to a resource, given its URI.
		/// </summary>
		/// <param name="Uri">URI</param>
		/// <param name="Grade">How well the poster would be able to post to a resource given the indicated URI.</param>
		/// <returns>If the poster can post to a resource with the indicated URI.</returns>
		public override bool CanPost(Uri Uri, out Grade Grade)
		{
			bool Result = Uri.Host.EndsWith("gatewayapi.com") || Uri.Host.EndsWith("gatewayapi.eu");

			Grade = Result ? Grade.Perfect : Grade.NotAtAll;
			return Result;
		}

		/// <summary>
		/// Posts to a resource, using a Uniform Resource Identifier (or Locator).
		/// </summary>
		/// <param name="Uri">URI</param>
		/// <param name="EncodedData">Encoded data to be posted.</param>
		/// <param name="ContentType">Content-Type of encoded data in <paramref name="EncodedData"/>.</param>
		/// <param name="Certificate">Optional client certificate to use in a Mutual TLS session.</param>
		/// <param name="RemoteCertificateValidator">Optional validator of remote certificates.</param>
		/// <param name="TimeoutMs">Timeout, in milliseconds.</param>
		/// <param name="Headers">Optional headers.</param>
		/// <returns>Encoded response.</returns>
		public override async Task<ContentBinaryResponse> PostAsync(Uri Uri, byte[] EncodedData, string ContentType, X509Certificate Certificate,
			EventHandler<RemoteCertificateEventArgs> RemoteCertificateValidator, int TimeoutMs, params KeyValuePair<string, string>[] Headers)
		{
			Dictionary<string, object> Request = (Dictionary<string, object>)JSON.Parse(Encoding.UTF8.GetString(EncodedData));
			List<string> Recipients = [];

			foreach (Dictionary<string, object> Recipient in (Array)Request["recipients"])
				Recipients.Add(Recipient["msisdn"].ToString()!);

			SmsMessage Message = new(Uri.Host, (string)Request["sender"], [.. Recipients], (string)Request["message"]);

			lock (messages)
			{
				if (error is not null)
					return new ContentBinaryResponse(error);

				messages.Add(Message);
			}

			if (Received is not null)
				await Received(Message);

			return new ContentBinaryResponse(JsonCodec.DefaultContentType, Encoding.UTF8.GetBytes("{\"ids\":[1]}"));
		}
	}
}
