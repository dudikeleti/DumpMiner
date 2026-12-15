import { Button, Disclosure, DisclosurePanel } from 'react-aria-components';

/**
 * How well a model did on DumpMiner's labelled corpus, from the `Investigation accuracy` workflow's scheduled run on
 * 2026-12-13 (docs/investigate.md, Measured results). Change it only with the numbers of a newer run.
 */
export const MEASURED = {
    model: 'qwen3.5:9b',
    withChecks: { right: 24, of: 25 },
    heldOut: { right: 8, of: 25 },
    overclaim: { wrong: 6, of: 17 },
} as const;

/** Says that AI help is experimental, and how often the measured model was right and wrong. */
export function Experimental() {
    const { model, withChecks, heldOut, overclaim } = MEASURED;
    return (
        <Disclosure className="experimental">
            <Button slot="trigger" className="react-aria-Button link small">
                <span className="tag caution">Experimental</span> How often it is right
            </Button>
            <DisclosurePanel>
                <p className="small">
                    A language model can be wrong. On DumpMiner&apos;s own test dumps, {model} named the problem in {withChecks.right} of {withChecks.of} dumps
                    when it read the checks&apos; results. Without them, as for a problem no check looks for, it named the problem in {heldOut.right} of{' '}
                    {heldOut.of}, and blamed a problem in {overclaim.wrong} of {overclaim.of} dumps built to have none or to mislead. The verdict and the
                    findings come from the checks, never from the model.
                </p>
            </DisclosurePanel>
        </Disclosure>
    );
}
