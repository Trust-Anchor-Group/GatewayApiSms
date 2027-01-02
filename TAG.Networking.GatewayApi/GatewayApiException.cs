using System;

namespace TAG.Networking.GatewayApi
{
	/// <summary>
	/// Error returned from the Gateway API
	/// </summary>
	public class GatewayApiException : Exception
	{
		/// <summary>
		/// Error returned from the Gateway API
		/// </summary>
		/// <param name="Code">Error code. Is null or empty, if the API did not return a code.</param>
		/// <param name="IncidentId">Incident ID</param>
		/// <param name="Message">Error message</param>
		public GatewayApiException(string Code, string IncidentId, string Message)
			: base((string.IsNullOrEmpty(Code) ? string.Empty : "Error Code: " + Code + "\r\n") +
				  "Incident ID: " + IncidentId +
				  "\r\nMessage: " + Message)
		{
			this.Code = Code;
			this.IncidentId = IncidentId;
			this.MessageString = Message;
		}

		/// <summary>
		/// Error code. Is null or empty, if the API did not return a code.
		/// </summary>
		public string Code { get; }

		/// <summary>
		/// Incident ID
		/// </summary>
		public string IncidentId { get; }

		/// <summary>
		/// Error message
		/// </summary>
		public string MessageString { get; }
	}
}
