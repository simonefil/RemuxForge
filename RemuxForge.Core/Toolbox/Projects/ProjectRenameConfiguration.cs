using RemuxForge.Core.Models;
using System;
using System.Collections.Generic;

namespace RemuxForge.Core.Toolbox.Projects
{
    /// <summary>
    /// Pila della rinomina del Project, senza i valori del catalogo: il metodo Catalogo li prende dall'abbinamento unico del
    /// Project al momento dell'uso
    /// </summary>
    public class ProjectRenameConfiguration
    {
        #region Proprietà

        /// <summary>
        /// Metodi nell'ordine di applicazione
        /// </summary>
        public List<RenameMethod> Methods { get; set; } = new List<RenameMethod>();

        #endregion

        #region Metodi pubblici

        /// <summary>
        /// Copia salvabile di un metodo: senza titolo né valori del catalogo
        /// </summary>
        /// <param name="method">Metodo della pila</param>
        /// <returns>Copia senza i valori del catalogo</returns>
        public static RenameMethod Stored(RenameMethod method)
        {
            RenameMethod copy = method.Clone();
            copy.CatalogTitle = "";
            copy.CatalogValues.Clear();
            return copy;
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
