using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Management.Automation;
using System.Management.Automation.Language;

namespace PSAppDeployToolkit.Foundation
{
    /// <summary>
    /// Represents the default configuration and string values for a module in the PSAppDeployToolkit.Foundation namespace.
    /// </summary>
    public sealed class ModuleDefaults
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="ModuleDefaults"/> class with the specified configuration and string values.
        /// </summary>
        /// <param name="defaults">A dictionary containing the default configuration and string values for the module.</param>
        /// <exception cref="ArgumentException">Thrown if defaults is null, or doesn't hold just a Config element of one script block and a
        /// Strings element of at least one, each under an empty key.</exception>
        /// <exception cref="InvalidCastException">Thrown if the Config script block's first statement isn't a hashtable expression.</exception>
        /// <exception cref="ArgumentOutOfRangeException">Thrown if the Config script block holds no statements.</exception>
        /// <exception cref="NullReferenceException">Thrown if the Config script block has no end block, such as one with only a begin block.</exception>
        public ModuleDefaults(IReadOnlyDictionary<string, IReadOnlyDictionary<string, ScriptBlock>> defaults)
        {
            if (defaults?.Count is not 2)
            {
                throw new ArgumentException("Defaults must contain 2 elements.", nameof(defaults));
            }
            if (!defaults.TryGetValue("Config", out IReadOnlyDictionary<string, ScriptBlock>? config))
            {
                throw new ArgumentException("Defaults must contain a 'Config' element.", nameof(defaults));
            }
            if (!defaults.TryGetValue("Strings", out IReadOnlyDictionary<string, ScriptBlock>? strings))
            {
                throw new ArgumentException("Defaults must contain a 'Strings' element.", nameof(defaults));
            }
            if (config?.Count is not 1)
            {
                throw new ArgumentException("Config element must contain 1 element.", nameof(defaults));
            }
            if (!(strings?.Count > 0))
            {
                throw new ArgumentException("Strings element must contain at least 1 element.", nameof(defaults));
            }
            if (!config.ContainsKey(string.Empty))
            {
                throw new ArgumentException("Config element must contain a single element with an empty key.", nameof(defaults));
            }
            if (!strings.ContainsKey(string.Empty))
            {
                throw new ArgumentException("Strings element must contain a single element with an empty key.", nameof(defaults));
            }
            ConfigAst = (HashtableAst)((CommandExpressionAst)((PipelineAst)((ScriptBlockAst)(Config = defaults["Config"])[string.Empty].Ast).EndBlock.Statements[0]).PipelineElements[0]).Expression;
            Strings = defaults["Strings"];
        }

        /// <summary>
        /// Gets the default configuration values for the module as a hashtable.
        /// </summary>
        /// <returns>A hashtable containing the default configuration values for the module.</returns>
        public IDictionary GetDefaultConfig()
        {
            return (Hashtable)ConfigAst.SafeGetValue();
        }

        /// <summary>
        /// Gets the default string values for the module as a hashtable.
        /// </summary>
        /// <param name="locale">The culture info representing the locale for which to retrieve the default string values.</param>
        /// <returns>A hashtable containing the default string values for the module.</returns>
        /// <exception cref="System.Collections.Generic.KeyNotFoundException">Thrown if the module has no default strings for <paramref name="locale"/>.</exception>
        public IDictionary GetDefaultStringTable(CultureInfo? locale = null)
        {
            return (Hashtable)((CommandExpressionAst)((PipelineAst)((ScriptBlockAst)Strings[locale?.Name ?? string.Empty].Ast).EndBlock.Statements[0]).PipelineElements[0]).Expression.SafeGetValue();
        }

        /// <summary>
        /// Gets the default configuration values for the module.
        /// </summary>
        public IReadOnlyDictionary<string, ScriptBlock> Config { get; }

        /// <summary>
        /// Gets the default string values for the module.
        /// </summary>
        public IReadOnlyDictionary<string, ScriptBlock> Strings { get; }

        /// <summary>
        /// Gets the abstract syntax tree (AST) representation of the default configuration values for the module.
        /// </summary>
        /// <remarks>This is stored off to improve performance by avoiding repeated AST parsing.</remarks>
        private readonly HashtableAst ConfigAst;
    }
}
