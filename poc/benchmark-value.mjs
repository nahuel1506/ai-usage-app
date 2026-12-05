// Thin CLI entrypoint & re-export shim for analytics/benchmark-value.mjs.
import { pathToFileURL } from 'node:url';
import { estimateBenchmarkValue, priceBenchmarkTokens, runBenchmarkValueCli } from './analytics/benchmark-value.mjs';

export { estimateBenchmarkValue, priceBenchmarkTokens };

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) {
  await runBenchmarkValueCli();
}
