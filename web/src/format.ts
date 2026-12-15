// South African formatting for money and dates. Amounts arrive as whole cents and are only turned into rand here, for
// display, so no arithmetic is ever done on fractions.

const rand = new Intl.NumberFormat('en-ZA', { style: 'currency', currency: 'ZAR' })
const shortDate = new Intl.DateTimeFormat('en-ZA', { day: 'numeric', month: 'short', year: 'numeric', timeZone: 'Africa/Johannesburg' })
const longDate = new Intl.DateTimeFormat('en-ZA', { day: 'numeric', month: 'long', year: 'numeric', timeZone: 'Africa/Johannesburg' })
const dateTime = new Intl.DateTimeFormat('en-ZA', {
  day: 'numeric',
  month: 'short',
  hour: '2-digit',
  minute: '2-digit',
  timeZone: 'Africa/Johannesburg',
})

export const money = (cents: number) => rand.format(cents / 100)

/** "12 Dec 2026", in South African time. */
export const day = (iso: string) => shortDate.format(new Date(iso))

/** "9 January 2027": used for promises, such as a resolution date, so they can't be misread. */
export const longDay = (iso: string) => longDate.format(new Date(isDateOnly(iso) ? `${iso}T12:00:00+02:00` : iso))

export const moment = (iso: string) => dateTime.format(new Date(iso))

/** Cents from what a person typed in rand, such as "299.50" or "299,50". Null if it is not a valid amount. */
export function centsFrom(text: string): number | null {
  const cleaned = text.replace(/[\sR]/g, '').replace(',', '.')
  if (!/^\d+(\.\d{1,2})?$/.test(cleaned)) {
    return null
  }

  const [whole = '0', fraction = ''] = cleaned.split('.')
  return Number(whole) * 100 + Number(fraction.padEnd(2, '0'))
}

function isDateOnly(value: string) {
  return /^\d{4}-\d{2}-\d{2}$/.test(value)
}

/**
 * Whether the bank is still working on a dispute, so the date it promised to resolve it by still applies. A declined
 * dispute waiting for a possible appeal, or one already resolved, has had its decision: the promise no longer fits.
 */
export function beingWorkedOn(status: string) {
  return ['Submitted', 'InReview', 'PendingApproval', 'AwaitingClientInfo', 'Appealed'].includes(status)
}
