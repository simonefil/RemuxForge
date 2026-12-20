using Microsoft.AspNetCore.Components.Server.Circuits;
using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace RemuxForge.Web.Services
{
    /// <summary>
    /// Restituisce al sistema la memoria rimasta libera quando il processo resta inattivo. Il processo inattivo non avvia più
    /// garbage collection: senza compattazione lo spazio libero di gen2 e LOH resta impegnato, e glibc tiene le pagine liberate
    /// dal codice nativo. Ogni fine di attività riarma un solo timer; allo scadere la memoria si restituisce se nessun lavoro è in corso
    /// </summary>
    public class MemoryReleaseScheduler : CircuitHandler
    {
        #region Costanti

        /// <summary>Inattività dopo la quale la memoria libera viene restituita</summary>
        private static readonly TimeSpan IDLE_DELAY = TimeSpan.FromSeconds(60);

        #endregion

        #region Variabili di classe

        /// <summary>Lavori in background e richieste multimediali in corso</summary>
        private static int s_activeWork;

        /// <summary>Timer a scatto singolo riarmato da ogni fine di attività</summary>
        private static readonly Timer s_idleTimer = new Timer(ReleaseMemory, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);

        #endregion

        #region Metodi pubblici

        /// <summary>
        /// Registra l'inizio di un lavoro che finisce di sicuro: un'operazione di una card, un lavoro che le sopravvive, una richiesta multimediale
        /// </summary>
        public static void EnterWork()
        {
            Interlocked.Increment(ref s_activeWork);
        }

        /// <summary>
        /// Registra la fine di un lavoro: l'ultimo che finisce riarma il timer di inattività
        /// </summary>
        public static void ExitWork()
        {
            if (Interlocked.Decrement(ref s_activeWork) == 0)
                s_idleTimer.Change(IDLE_DELAY, Timeout.InfiniteTimeSpan);
        }

        /// <summary>
        /// Ogni attività del circuito Blazor riarma il timer quando finisce. Non conta come lavoro: l'attività copre solo la parte
        /// sincrona della chiamata, non l'operazione asincrona che avvia. La fine di quell'operazione la segnala la conferma del
        /// render che la segue, anch'essa attività del circuito
        /// </summary>
        /// <param name="next">Gestore successivo della pipeline</param>
        /// <returns>Gestore che riarma il timer a fine attività</returns>
        public override Func<CircuitInboundActivityContext, Task> CreateInboundActivityHandler(Func<CircuitInboundActivityContext, Task> next)
        {
            return async context =>
            {
                try
                {
                    await next(context);
                }
                finally
                {
                    s_idleTimer.Change(IDLE_DELAY, Timeout.InfiniteTimeSpan);
                }
            };
        }

        #endregion

        #region Metodi privati

        /// <summary>
        /// Compatta lo heap gestito e restituisce le pagine libere, se allo scadere dell'inattività nessun lavoro è in corso; altrimenti
        /// la fine dell'ultimo lavoro riarmerà il timer
        /// </summary>
        /// <param name="state">Non usato</param>
        private static void ReleaseMemory(object state)
        {
            if (Volatile.Read(ref s_activeWork) != 0)
                return;

            // I finalizzatori girano prima della compattazione: un wrapper nativo non rilasciato libera la sua memoria adesso, non mai
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, true, true);

            // glibc tiene nelle arene dei thread le pagine liberate dal codice nativo (OpenCV, Skia, Vulkan): malloc_trim le restituisce
            // tutte. Altrove (musl, macOS, Windows) la funzione non c'è o non serve
            if (OperatingSystem.IsLinux())
            {
                try
                {
                    MallocTrim(UIntPtr.Zero);
                }
                catch (DllNotFoundException)
                {
                }
                catch (EntryPointNotFoundException)
                {
                }
            }
        }

        /// <summary>
        /// Restituisce al sistema le pagine libere di tutte le arene di malloc di glibc
        /// </summary>
        /// <param name="pad">Spazio da lasciare in cima allo heap principale</param>
        /// <returns>1 se è stata restituita memoria, altrimenti 0</returns>
        [DllImport("libc.so.6", EntryPoint = "malloc_trim")]
        private static extern int MallocTrim(UIntPtr pad);

        #endregion
    }
}
