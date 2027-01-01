using CounterStrikeSharp.API.Core;
using System;
using System.Collections.Generic;
using System.Linq;
using CounterStrikeSharp.API.Modules.Entities;

namespace CounterStrikeSharp.API.Modules.Admin
{

    [AttributeUsage(AttributeTargets.Method, AllowMultiple = true, Inherited = true)]
    public class RequiresPermissions : BaseRequiresPermissions
    {
        public RequiresPermissions(params string[] permissions) : base(permissions) { }

        public override bool CanExecuteCommand(CCSPlayerController? caller)
        {
            if (caller == null) return true;
            if (AdminManager.PlayerHasCommandOverride(caller, Command))
            {
                return AdminManager.GetPlayerCommandOverrideState(caller, Command);
            }
            if (!base.CanExecuteCommand(caller)) return false;

            var (userPermissions, groupPermissions) = SplitPermissions();

            if (!AdminManager.PlayerHasPermissions(caller, userPermissions))
            {
                return false;
            }
            if (!AdminManager.PlayerInGroup(caller, groupPermissions))
            {
                return false;
            }

            return true;
        }

        // Separate from CanExecuteCommand so that unit tests can call it without a player.
        internal (string[] User, string[] Group) SplitPermissions()
        {
            // Invalid entries stay in the user permissions, because PlayerHasPermissions denies them.
            var permissions = Permissions.ToLookup(PermissionCharacters.IsGroup);
            return (permissions[false].ToArray(), permissions[true].ToArray());
        }
    }
}
