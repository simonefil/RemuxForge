namespace RemuxForge.Core.Infrastructure
{
    /// <summary>
    /// Contenuto di un file privato di impostazioni gestito da <see cref="PrivateSettingsService{T}"/>
    /// </summary>
    /// <typeparam name="T">Tipo delle impostazioni</typeparam>
    public interface IPrivateSettings<T>
    {
        /// <summary>
        /// Crea una copia
        /// </summary>
        /// <returns>Copia delle impostazioni</returns>
        T Clone();
    }
}
