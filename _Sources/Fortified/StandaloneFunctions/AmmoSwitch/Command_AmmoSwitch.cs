using System.Collections.Generic;
using UnityEngine;
using Verse;

namespace Fortified
{
    /// <summary>
    /// Ammo switch gizmo. Every selected holder (pawn or turret) of the same weapon def shares one button;
    /// clicking it opens a single menu and the chosen ammo is applied to all of them.
    /// </summary>
    public class Command_AmmoSwitch : Command_Action
    {
        public readonly CompAmmoSwitch comp;

        /// <summary>The pawn or turret holding the weapon: pawns switch through a job, others instantly.</summary>
        public readonly Thing user;

        // Enabled commands of the same gizmo group. GizmoGridDrawer hands them in through
        // InheritInteractionsFrom right before it calls ProcessInput on the clicked command.
        private readonly List<Command_AmmoSwitch> groupMates = new List<Command_AmmoSwitch>();

        public Command_AmmoSwitch(CompAmmoSwitch comp, Thing user)
        {
            this.comp = comp;
            this.user = user;
            action = OpenMenu;
        }

        public override bool GroupsWith(Gizmo other)
        {
            // Menu entries act by ammo index, so only holders of the same weapon def may share a button.
            if (other is Command_AmmoSwitch mate && mate.comp?.parent?.def != comp?.parent?.def)
            {
                return false;
            }
            return base.GroupsWith(other);
        }

        public override bool InheritInteractionsFrom(Gizmo other)
        {
            // Collect the grouped commands instead of letting each open its own menu: the window stack keeps
            // only one FloatMenu, so the last one replaced the rest and just a single holder got switched.
            if (other is Command_AmmoSwitch mate)
            {
                if (!groupMates.Contains(mate))
                {
                    groupMates.Add(mate);
                }
                return false;
            }
            return base.InheritInteractionsFrom(other);
        }

        public override void ProcessInput(Event ev)
        {
            try
            {
                base.ProcessInput(ev);
            }
            finally
            {
                groupMates.Clear();
            }
        }

        private void OpenMenu()
        {
            List<Command_AmmoSwitch> targets = new List<Command_AmmoSwitch>();
            AddTarget(targets, this);
            foreach (Command_AmmoSwitch mate in groupMates)
            {
                AddTarget(targets, mate);
            }
            if (targets.Count == 0) return;

            List<FloatMenuOption> options = targets[0].comp.GetSwitchMenuOptions(targets);
            if (options.NullOrEmpty()) return;
            Find.WindowStack.Add(new FloatMenu(options));
        }

        private static void AddTarget(List<Command_AmmoSwitch> targets, Command_AmmoSwitch command)
        {
            if (command.comp == null || !command.comp.HasAnyAmmoOption) return;
            if (!CompAmmoSwitch.PlayerCanSwitch(command.user)) return;
            for (int i = 0; i < targets.Count; i++)
            {
                if (targets[i].comp == command.comp) return;
            }
            targets.Add(command);
        }
    }
}
