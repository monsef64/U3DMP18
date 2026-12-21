// safety fuse for weaver to flip.
// runtime can check this to ensure weaving succeded.
// otherwise running server/client would give lots of random 'writer not found' etc. errors.
// this is much cleaner.
//
// note that ILPostProcessor errors already block entering playmode.
// however, issues could still stop the weaving from running at all.
// WeaverFuse can check if it actually ran.
namespace Mirror
{
    public static class WeaverFuse
    {
        // ILPostProcessor flips this method while weaving Mirror.dll.
        // The legacy hook cannot modify the loaded Mirror assembly, so check
        // that the separately woven bootstrap registered a core message.
        public static bool Weaved() =>
#if UNITY_2020_3_OR_NEWER
            false;
#else
            Reader<ReadyMessage>.read != null && Writer<ReadyMessage>.write != null;
#endif
    }
}
