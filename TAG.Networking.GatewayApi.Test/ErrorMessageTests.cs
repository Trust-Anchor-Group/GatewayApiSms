using System.Net;
using System.Net.Sockets;
using System.Text;
using Waher.Content;
using WebException = Waher.Content.Getters.WebException;

namespace TAG.Networking.GatewayApi.Test
{
	/// <summary>
	/// Tests what is shown when GatewayAPI refuses a request. A web server on this computer takes the place of GatewayAPI.com. No SMS messages
	/// are sent, and no keys are needed.
	/// </summary>
	[TestClass]
	public sealed class ErrorMessageTests
	{
		private const string TestKey = "TestKey-5f0c7d";
		private const string TestSecret = "TestSecret-92ab41";
		private const string TestToken = "TestToken-e3b860";
		private const string IncidentId = "d8127429-fa0c-4316-b1f2-e610c3958f43";

		/// <summary>
		/// The IP address is shown, if it is not permitted to send messages.
		/// </summary>
		/// <param name="Simple">If the simple version of the API is used.</param>
		[TestMethod]
		[DataRow(false)]
		[DataRow(true)]
		public async Task Test_01_UnauthorizedIpAddress(bool Simple)
		{
			GatewayApiException ex = await GetApiError(CreateError("0x0213", "Unauthorized IP-address: %1", "[\"203.0.113.7\"]"), Simple);

			Assert.AreEqual("0x0213", ex.Code);
			Assert.AreEqual(IncidentId, ex.IncidentId);
			Assert.AreEqual("Unauthorized IP-address: 203.0.113.7", ex.MessageString);
			Assert.AreEqual("Error Code: 0x0213\r\nIncident ID: " + IncidentId + "\r\nMessage: Unauthorized IP-address: 203.0.113.7", ex.Message);
		}

		/// <summary>
		/// Values are returned separately from the text.
		/// </summary>
		/// <param name="Text">Text returned.</param>
		/// <param name="Variables">Values returned, as JSON, or null if none are returned.</param>
		/// <param name="Expected">Expected text.</param>
		[TestMethod]
		[DataRow("Unauthorized operator: MCC %1, MNC %2", "[\"234\",\"01\"]", "Unauthorized operator: MCC 234, MNC 01")]
		[DataRow("%2, %1, %2", "[\"A\",\"B\"]", "B, A, B")]
		[DataRow("%1 and %2", "[\"%2\",\"%1\"]", "%2 and %1")]
		[DataRow("%1 and %10", "[\"A\",2,3,4,5,6,7,8,9,\"J\"]", "A and J")]
		[DataRow("MSISDN %1 blacklisted", "[44770090012345]", "MSISDN 44770090012345 blacklisted")]
		[DataRow("MSISDNs %1 is duplicated", "[[44770090012345,44770090012346]]", "MSISDNs [44770090012345,44770090012346] is duplicated")]
		[DataRow("%1 and %2", "[\"A\"]", "A and %2")]
		[DataRow("%0, 100%, %x, %99999999999", "[\"A\"]", "%0, 100%, %x, %99999999999")]
		[DataRow("%1", "[]", "%1")]
		[DataRow("%1", "\"A\"", "%1")]
		[DataRow("%1", null, "%1")]
		[DataRow("Invalid password", null, "Invalid password")]
		public async Task Test_02_Variables(string Text, string? Variables, string Expected)
		{
			Assert.AreEqual(Expected, (await GetApiError(CreateError("0x0001", Text, Variables))).MessageString);
		}

		/// <summary>
		/// The code is left out of the response, if it is empty.
		/// </summary>
		[TestMethod]
		public async Task Test_03_NoCode()
		{
			GatewayApiException ex = await GetApiError(CreateError(null, "Missing required parameter %1", "[\"sender\"]"));

			Assert.IsNull(ex.Code);
			Assert.AreEqual(IncidentId, ex.IncidentId);
			Assert.AreEqual("Incident ID: " + IncidentId + "\r\nMessage: Missing required parameter sender", ex.Message);
		}

		/// <summary>
		/// Keys must not be written to event logs, even if they are returned in the response.
		/// </summary>
		/// <param name="Credential">Returned in the response.</param>
		[TestMethod]
		[DataRow(TestKey)]
		[DataRow(TestSecret)]
		[DataRow(TestToken)]
		public async Task Test_04_CredentialsAreHidden(string Credential)
		{
			GatewayApiException ex = await GetApiError(CreateError("0x0210", "Invalid username: %1", "[\"" + Credential + ":\"]"));

			Assert.AreEqual("Invalid username: ***:", ex.MessageString);
			Assert.DoesNotContain(Credential, ex.ToString());

			ex = await GetApiError(CreateError("0x0210", "Invalid username: " + Credential, null));

			Assert.AreEqual("Invalid username: ***", ex.MessageString);
			Assert.DoesNotContain(Credential, ex.ToString());
		}

		/// <summary>
		/// A client without credentials shows errors as well.
		/// </summary>
		[TestMethod]
		public async Task Test_05_NoCredentials()
		{
			GatewayApiException ex = (GatewayApiException)await GetError("application/json", CreateError("0x0210", "Invalid username: %1", "[\"\"]"),
				false, string.Empty, string.Empty, string.Empty);

			Assert.AreEqual("Invalid username: ", ex.MessageString);
		}

		/// <summary>
		/// Other responses are returned as they are.
		/// </summary>
		/// <param name="ContentType">Content-Type of response.</param>
		/// <param name="Content">Content of response.</param>
		[TestMethod]
		[DataRow("application/json", "{\"message\":\"Unauthorized IP-address: %1\",\"variables\":[\"203.0.113.7\"]}")]
		[DataRow("application/json", "{\"incident_uuid\":\"" + IncidentId + "\",\"code\":\"0x0213\"}")]
		[DataRow("application/json", "[1,2,3]")]
		[DataRow("text/plain", "Forbidden")]
		[DataRow("text/plain", "")]
		public async Task Test_06_OtherResponses(string ContentType, string Content)
		{
			Exception ex = await GetError(ContentType, Content);

			Assert.IsInstanceOfType<WebException>(ex);
			Assert.AreEqual(HttpStatusCode.Forbidden, ((WebException)ex).StatusCode);
		}

		/// <summary>
		/// Creates an error, as returned by GatewayAPI.
		/// </summary>
		/// <param name="Code">Code, or null if none.</param>
		/// <param name="Text">Text</param>
		/// <param name="Variables">Values, as JSON, or null if none.</param>
		/// <returns>JSON</returns>
		private static string CreateError(string? Code, string Text, string? Variables)
		{
			StringBuilder sb = new();

			sb.Append('{');

			if (Code is not null)
				sb.Append("\"code\":\"").Append(Code).Append("\",");

			sb.Append("\"incident_uuid\":\"").Append(IncidentId).Append("\",\"message\":\"").Append(JSON.Encode(Text)).Append('"');

			if (Variables is not null)
				sb.Append(",\"variables\":").Append(Variables);

			return sb.Append('}').ToString();
		}

		/// <summary>
		/// Gets the error shown when GatewayAPI returns an error.
		/// </summary>
		/// <param name="Json">Error returned.</param>
		/// <param name="Simple">If the simple version of the API is used.</param>
		private static async Task<GatewayApiException> GetApiError(string Json, bool Simple = false)
		{
			Exception ex = await GetError("application/json", Json, Simple);
			Assert.IsInstanceOfType<GatewayApiException>(ex);
			return (GatewayApiException)ex;
		}

		/// <summary>
		/// Tries to send a message to a web server that refuses it.
		/// </summary>
		/// <param name="ContentType">Content-Type of response.</param>
		/// <param name="Content">Content of response.</param>
		/// <param name="Simple">If the simple version of the API is used.</param>
		/// <param name="Key">Key</param>
		/// <param name="Secret">Secret</param>
		/// <param name="Token">Token</param>
		/// <returns>Error</returns>
		private static async Task<Exception> GetError(string ContentType, string Content, bool Simple = false, string Key = TestKey,
			string Secret = TestSecret, string Token = TestToken)
		{
			string Endpoint = "http://localhost:" + GetFreePort().ToString() + "/";

			using HttpListener Server = new();
			Server.Prefixes.Add(Endpoint);
			Server.Start();

			using GatewayApiClient Client = new(Key, Secret, Token, Endpoint, AuthenticationMethod.Token);

			Task<object> Sent = Simple ?
				Client.SendSimpleMessage("Unit Test", "Testing", "+44770090012345") :
				Client.SendMessage("Unit Test", "Testing", "+44770090012345");

			HttpListenerContext Context = await Server.GetContextAsync().WaitAsync(TimeSpan.FromSeconds(30));

			Assert.AreEqual(Simple ? "GET" : "POST", Context.Request.HttpMethod);

			Context.Response.StatusCode = (int)HttpStatusCode.Forbidden;
			Context.Response.ContentType = ContentType;
			Context.Response.Close(Encoding.UTF8.GetBytes(Content), true);

			return await Assert.ThrowsAsync<Exception>(() => Sent.WaitAsync(TimeSpan.FromSeconds(30)));
		}

		private static int GetFreePort()
		{
			using TcpListener Listener = new(IPAddress.Loopback, 0);

			Listener.Start();
			return ((IPEndPoint)Listener.LocalEndpoint).Port;
		}
	}
}
