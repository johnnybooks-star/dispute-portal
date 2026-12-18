/** South African phone numbers as the API writes them, for example "0860 000 000". */
const phoneNumber = /(0\d{2,3} \d{3} \d{3,4})/

/** Text from the API, with any phone number in it made a tap-to-call link. */
export function WithPhoneLinks({ text }: { text: string }) {
  return (
    <>
      {text.split(phoneNumber).map((part, i) =>
        i % 2 === 1 ? (
          <a key={i} href={`tel:${part.replace(/ /g, '')}`}>
            {part}
          </a>
        ) : (
          part
        ),
      )}
    </>
  )
}
