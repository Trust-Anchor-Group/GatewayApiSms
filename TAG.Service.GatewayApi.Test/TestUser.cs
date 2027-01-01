using Waher.Security;

namespace TAG.Service.GatewayApi.Test
{
	/// <summary>
	/// User with all privileges.
	/// </summary>
	internal sealed class TestUser : IUser
	{
		public string UserName => "Test";
		public string FederatedUserName => "Test";
		public string FriendlyName => "Test";
		public string PasswordHash => string.Empty;
		public string PasswordHashType => string.Empty;

		public bool HasPrivilege(string Privilege) => true;
	}
}
