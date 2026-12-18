// <copyright file="InspectorSettings.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace Inspector
{
    using GameHelper.Plugin;

    /// <summary>
    ///     <see cref="InspectorCore" /> settings.
    /// </summary>
    public sealed class InspectorSettings : IPSettings
    {
        /// <summary>Named pipe the bridge connects to (\\.\pipe\NAME).</summary>
        public string PipeName = "GameHelperInspector";

        /// <summary>Max time per frame spent answering queued requests.</summary>
        public int FrameBudgetMs = 8;
    }
}
