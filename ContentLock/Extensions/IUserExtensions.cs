using Umbraco.Cms.Core.Models.Membership;
using Umbraco.Extensions;

namespace ContentLock.Extensions
{
    public static class IUserExtensions
    {
        public static bool HasPermission(this IUser user, string permission)
        {
            return user.Groups.SelectMany(g => g.Permissions).InvariantContains(permission);
        }

        /// <summary>Whether the user has the Unlocker permission (<see cref="Constants.Permission"/>).</summary>
        public static bool HasContentUnlockPermission(this IUser user)
        {
            return user.HasPermission(Constants.Permission);
        }

        /// <summary>Whether the user has the Lock permission (<see cref="Constants.LockPermission"/>).</summary>
        public static bool HasContentLockPermission(this IUser user)
        {
            return user.HasPermission(Constants.LockPermission);
        }

    }
}
