using System;
using UnityEngine;

namespace Nova.Components
{
    /// <summary>Marks a serialized field as visible but non-editable in the Inspector.</summary>
    [AttributeUsage(AttributeTargets.Field, Inherited = true)]
    public sealed class ReadOnlyAttribute : PropertyAttribute
    {
    }
}
