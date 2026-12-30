using Xunit;

namespace Malx_AI.Tests
{
    public class CudaRuntimeCheckTests
    {
        [Fact]
        public void NamesEachRuntimeLibraryThatCannotBeLoaded()
        {
            Assert.Empty(CudaRuntimeCheck.Missing(_ => true));
            Assert.Equal(new[] { "cublas64_12.dll" }, CudaRuntimeCheck.Missing(name => name.StartsWith("cudart")));
            Assert.Equal(CudaRuntimeCheck.Required, CudaRuntimeCheck.Missing(_ => false));
        }
    }
}
