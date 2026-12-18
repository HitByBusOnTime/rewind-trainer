// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;

namespace osu.Game.Configuration
{
    /// <summary>
    /// Put on a class which inherits a property with a <see cref="SettingSourceAttribute"/> but doesn't use it, so it's not offered as a setting or saved as one.
    /// </summary>
    [AttributeUsage(AttributeTargets.Class)]
    public class HidesSettingAttribute : Attribute
    {
        public string Property { get; }

        public HidesSettingAttribute(string property)
        {
            Property = property;
        }
    }
}
