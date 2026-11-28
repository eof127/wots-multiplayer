using System;
using System.Collections.Generic;
using System.IO;
using Mono.Cecil;

namespace WotSMultiplayer.Core
{
    /// <summary>
    /// Lists the game members this plugin's code uses that the installed game lacks or doesn't make public. Such a reference
    /// compiles against the supported game build but throws (MissingMethodException, MethodAccessException...) the first
    /// time the method that holds it runs on another build — e.g. a player on the previous game version (Steam "betas"
    /// branch) or with a mod that replaces Assembly-CSharp.dll (GitHub report 2026-11-28: CampaignSync.Apply failed on every
    /// snapshot because CampaignInterface.IsCreatingNewMobileGroup is private there).
    /// Reads metadata only (Mono.Cecil, shipped with BepInEx); no Unity or game code runs, so it can also be tested offline.
    /// </summary>
    internal static class CompatScanner
    {
        internal const string GameAssemblyName = "Assembly-CSharp";

        /// <summary>One line per problem, e.g. "missing method CampaignAI::Foo(...)", "not public: method ...". Empty = all fine.</summary>
        internal static List<string> Scan(string pluginPath, string managedDir)
        {
            var problems = new List<string>();
            var seen = new HashSet<string>();
            var resolver = new DefaultAssemblyResolver();
            resolver.AddSearchDirectory(managedDir);
            string pluginDir = Path.GetDirectoryName(pluginPath);
            if (!string.IsNullOrEmpty(pluginDir)) resolver.AddSearchDirectory(pluginDir);
            try
            {
                ModuleDefinition module = ModuleDefinition.ReadModule(pluginPath, new ReaderParameters { AssemblyResolver = resolver });
                try
                {
                    foreach (TypeReference tr in module.GetTypeReferences())
                    {
                        if (!FromGame(tr)) continue;
                        TypeDefinition td = ResolveType(tr);
                        if (td == null) Add(problems, seen, "missing type " + tr.FullName);
                        else if (!Visible(td)) Add(problems, seen, "not public: type " + tr.FullName);
                    }
                    foreach (MemberReference mr in module.GetMemberReferences())
                    {
                        if (mr.DeclaringType == null || !FromGame(mr.DeclaringType)) continue;
                        string kind = mr is FieldReference ? "field" : "method";
                        bool isPublic;
                        if (!TryResolve(mr, out isPublic)) Add(problems, seen, "missing " + kind + " " + mr.FullName);
                        else if (!isPublic) Add(problems, seen, "not public: " + kind + " " + mr.FullName);
                    }
                }
                finally { module.Dispose(); }
            }
            finally { resolver.Dispose(); }
            return problems;
        }

        private static void Add(List<string> problems, HashSet<string> seen, string line)
        {
            if (seen.Add(line)) problems.Add(line);
        }

        /// <summary>A type (or member's declaring type) defined in the game assembly; arrays, pointers etc. are runtime types.</summary>
        private static bool FromGame(TypeReference tr)
        {
            if (tr is TypeSpecification && !(tr is GenericInstanceType)) return false;
            TypeReference element = tr.GetElementType();
            while (element.DeclaringType != null) element = element.DeclaringType; // nested types carry the outer type's scope
            IMetadataScope scope = element.Scope;
            if (scope == null) return false;
            string name = scope is ModuleDefinition ? ((ModuleDefinition)scope).Assembly.Name.Name : scope.Name;
            return name == GameAssemblyName;
        }

        private static TypeDefinition ResolveType(TypeReference tr)
        {
            try { return tr.Resolve(); }
            catch (Exception) { return null; }
        }

        private static bool TryResolve(MemberReference mr, out bool isPublic)
        {
            isPublic = false;
            try
            {
                var f = mr as FieldReference;
                if (f != null)
                {
                    FieldDefinition fd = f.Resolve();
                    if (fd == null) return false;
                    isPublic = fd.IsPublic && Visible(fd.DeclaringType);
                    return true;
                }
                var m = mr as MethodReference;
                if (m != null)
                {
                    MethodDefinition md = m.Resolve();
                    if (md == null) return false;
                    isPublic = md.IsPublic && Visible(md.DeclaringType);
                    return true;
                }
            }
            catch (Exception) { return false; }
            isPublic = true; // other member kinds (events, properties) are reached through their methods
            return true;
        }

        private static bool Visible(TypeDefinition td)
        {
            if (td == null) return false;
            if (td.IsNested) return td.IsNestedPublic && Visible(td.DeclaringType);
            return td.IsPublic;
        }
    }
}
