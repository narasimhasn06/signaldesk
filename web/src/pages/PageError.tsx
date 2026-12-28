import { useRouteError } from 'react-router'
import { Button, Card, PageHeader } from '../components/ui'

/** Shown in place of a page that broke; the menu and the other pages keep working. */
export default function PageError() {
  const error = useRouteError()
  return (
    <>
      <PageHeader title="This page didn’t open" subtitle="The rest of SignalDesk still works: use the menu." />
      <Card>
        <p className="text-sm">Reload the page. If it happens again, send a screenshot of this message:</p>
        <p className="mt-2 rounded-lg bg-sunken px-3 py-2 font-mono text-label break-words">{window.location.pathname}: {error instanceof Error ? error.message : String(error)}</p>
        <Button className="mt-3" onClick={() => window.location.reload()}>Reload</Button>
      </Card>
    </>
  )
}
