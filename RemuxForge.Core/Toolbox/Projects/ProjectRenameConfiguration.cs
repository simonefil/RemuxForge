using RemuxForge.Core.Models;
using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace RemuxForge.Core.Toolbox.Projects
{
    /// <summary>
    /// Pila di rinomina salvata dal tool Rinomina per il Project, senza i valori del catalogo: il metodo Catalogo li prende
    /// dall'abbinamento unico del Project al momento dell'uso
    /// </summary>
    public class ProjectRenameConfiguration
    {
        #region Proprietà

        /// <summary>
        /// Metodi nell'ordine di applicazione
        /// </summary>
        public List<RenameMethod> Methods { get; set; } = new List<RenameMethod>();

        /// <summary>
        /// True se la pila usa il metodo Catalogo: un episodio senza abbinamento non ha il suo nome
        /// </summary>
        [JsonIgnore]
        public bool UsesCatalog
        {
            get { return this.Methods.Exists(method => method.MethodType == RenameMethodType.Catalog); }
        }

        #endregion

        #region Metodi pubblici

        /// <summary>
        /// Configurazione salvabile dalla pila del tool: copie dei metodi senza titolo né valori del catalogo
        /// </summary>
        /// <param name="methods">Pila del tool</param>
        /// <returns>Configurazione</returns>
        public static ProjectRenameConfiguration FromMethods(IEnumerable<RenameMethod> methods)
        {
            ProjectRenameConfiguration configuration = new ProjectRenameConfiguration();
            foreach (RenameMethod method in methods)
            {
                RenameMethod copy = method.Clone();
                copy.CatalogTitle = "";
                copy.CatalogValues.Clear();
                configuration.Methods.Add(copy);
            }

            return configuration;
        }

        /// <summary>
        /// Pila pronta per il motore: copie dei metodi con titolo e valori del catalogo per i percorsi dati
        /// </summary>
        /// <param name="title">Titolo abbinato</param>
        /// <param name="values">Valori dei segnaposto per percorso del file</param>
        /// <returns>Metodi nell'ordine di applicazione</returns>
        public List<RenameMethod> ToMethods(string title, Dictionary<string, Dictionary<string, string>> values)
        {
            List<RenameMethod> methods = new List<RenameMethod>();
            foreach (RenameMethod method in this.Methods)
            {
                RenameMethod copy = method.Clone();
                if (copy.MethodType == RenameMethodType.Catalog)
                {
                    copy.CatalogTitle = title;
                    foreach (KeyValuePair<string, Dictionary<string, string>> pair in values)
                        copy.CatalogValues[pair.Key] = new Dictionary<string, string>(pair.Value, StringComparer.Ordinal);
                }
                methods.Add(copy);
            }

            return methods;
        }

        #endregion
    }
}
