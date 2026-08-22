using UnityEngine;

public class FinishZone : MonoBehaviour
{
    public TrainingManager trainingManager;

    private void OnTriggerEnter(Collider other)
    {
        Rigidbody rb =
            other.GetComponentInParent<Rigidbody>();

        if (rb != null && rb == trainingManager.car)
        {
            Debug.Log("Finish 도착!");

            trainingManager.ResetEpisode();
        }
    }
}
