using Paiwise;
using System;
using System.Threading.Tasks;
using Waher.Runtime.Inventory;

namespace TAG.Service.GatewayApi
{
	/// <summary>
	/// Authentication of users with mobile phone numbers, using codes sent in SMS messages, via the Remote Login API.
	/// </summary>
	public class SmsAuthenticator : IRemoteAuthenticator
	{
		/// <summary>
		/// Address Type: SMS
		/// </summary>
		public const string SmsAddressType = "SMS";

		/// <summary>
		/// Markdown description of the SMS authenticator.
		/// </summary>
		public const string SmsDescriptionMarkdown =
			"The address is a mobile phone number in international number format, such as `+46701234567`: A plus sign, the " +
			"country code and the rest of the number, without spaces or other separators. The Neuron(R) sends an SMS message " +
			"with a six-digit code to the number. A Challenge URI is returned. It is a *Magic Link* to a page where the user " +
			"enters the code. The client must open it. The user needs neither a digital identity, nor an app. The login shows " +
			"that the user can read messages sent to the number. It does not show who the user is. Requires the privilege " +
			"`RemoteLogin.Type.SMS`. Cannot be used with the response method `DelayedResponse`, since the client would not " +
			"receive the link until the login has ended.";

		/// <summary>
		/// Authentication of users with mobile phone numbers, using codes sent in SMS messages, via the Remote Login API.
		/// </summary>
		public SmsAuthenticator()
		{
		}

		/// <summary>
		/// Address Type the authenticator supports.
		/// </summary>
		public string SupportedAddressType => SmsAddressType;

		/// <summary>
		/// Markdown text describing the authenticator, for inclusion in API documentation.
		/// </summary>
		public string MarkdownDescription => SmsDescriptionMarkdown;

		/// <summary>
		/// How well the remote identifier is supported.
		/// </summary>
		/// <param name="RemoteIdentifier">Remote identifier.</param>
		/// <returns>Support grade.</returns>
		public Grade Supports(IRemoteIdentifier RemoteIdentifier)
		{
			return string.Equals(RemoteIdentifier.AddressType, SmsAddressType, StringComparison.InvariantCultureIgnoreCase) ?
				Grade.Excellent : Grade.NotAtAll;
		}

		/// <summary>
		/// Creates a remote authentication object instance for a remote identifier.
		/// </summary>
		/// <param name="RemoteIdentifier">Remote identifier.</param>
		/// <returns>Remote Authentication instance.</returns>
		public Task<IRemoteAuthentication> CreateAuthentication(IRemoteIdentifier RemoteIdentifier)
		{
			return Task.FromResult<IRemoteAuthentication>(
				new SmsRemoteAuthentication(RemoteIdentifier.Address));
		}
	}
}
