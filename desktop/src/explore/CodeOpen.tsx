import { useState } from 'react';
import { Button, Form, Input, Label, TextField } from 'react-aria-components';
import { useExplorer } from './context';
import { PlaceLink } from './links';
import { codePlace, usagesPlace, type Place } from './places';

interface Asked {
    readonly label: string;
    readonly initial?: string;
}

/** The way from any code to where the user picks some. */
export function OtherCode() {
    return (
        <p className="small">
            <PlaceLink to={{ tab: 'code', target: null }}>Other code</PlaceLink>
        </p>
    );
}

/** The field that opens a method or a type by what the user types. */
export function CodeOpen(props: Asked) {
    return <Open {...props} button="Open" to={codePlace} />;
}

/** The field that finds the code that sets and uses a member by its name. */
export function UsagesOpen(props: Asked) {
    return <Open {...props} button="Find" to={usagesPlace} />;
}

function Open({ label, initial = '', button, to }: Asked & { button: string; to: (target: string) => Place }) {
    const explorer = useExplorer();
    const [text, setText] = useState(initial);
    return (
        <Form
            className="code-open"
            onSubmit={(event) => {
                event.preventDefault();
                const target = text.trim();
                if (target !== '') {
                    explorer?.go(to(target));
                }
            }}
        >
            <TextField value={text} onChange={setText}>
                <Label>{label}</Label>
                <Input className="react-aria-Input mono" />
            </TextField>
            <Button type="submit">{button}</Button>
        </Form>
    );
}
