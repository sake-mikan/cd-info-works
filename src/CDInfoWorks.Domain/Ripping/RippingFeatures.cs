namespace CDInfoWorks.Domain.Ripping;

public static class RippingFeatures
{
    public static bool AccurateRip =>
#if CDINFOWORKS_ACCURATERIP
        true;
#else
        false;
#endif
}
